using System.Globalization;
using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A post or reply (<c>PostId</c>) its writer scheduled in a channel (T-986), seen only by them. Microsoft Support "Schedule channel
/// messages in Microsoft Teams" (support.microsoft.com/en-us/teams/teams-channels/schedule-channel-messages-in-microsoft-teams, read
/// 2026-12-26): "Your channel message will be automatically delivered at the scheduled date and time."; "Edit or cancel your message at any
/// time before it's posted." The names are null once the writer no longer reads the channel.</summary>
public sealed record ScheduledPostDto(Guid Id, Guid TeamId, Guid ChannelId, Guid? PostId, string? TeamName, string? ChannelName, string? PostTitle,
    string? Subject, string Text, string? Html, DateTimeOffset SendAt, ScheduledMessageStatus Status, string? FailureCode, string? FailureReason,
    string? AnnouncementColor, IReadOnlyList<DraftFileDto> Files, bool AlsoToChannel, bool RepliesLimited, MessageImportance Importance);

public sealed record GetMyScheduledPosts : IRequest<IReadOnlyList<ScheduledPostDto>>;

public sealed record ScheduleChannelPost(Guid TeamId, Guid ChannelId, Guid? PostId, string Text, DateTimeOffset SendAt, string? Html = null, string? Subject = null,
    string? AnnouncementColor = null, Guid? AnnouncementImageId = null, IReadOnlyList<Guid>? AttachmentIds = null, bool AlsoToChannel = false,
    bool RepliesLimited = false, MessageImportance Importance = MessageImportance.Normal)
    : IRequest<ScheduledPostDto>;

/// <summary>Changes the subject, text and time; the files and the other choices stay. One that could not be sent waits again.</summary>
public sealed record UpdateScheduledPost(Guid Id, string Text, DateTimeOffset SendAt, string? Html = null, string? Subject = null) : IRequest<ScheduledPostDto>;

/// <summary>Sends it at once. When it may not be sent the caller is told why and it stays as it was.</summary>
public sealed record SendScheduledPostNow(Guid Id, string? DlpOverrideReason = null) : IRequest<Guid>;

public sealed record DeleteScheduledPost(Guid Id) : IRequest;

public sealed class ScheduleChannelPostValidator : AbstractValidator<ScheduleChannelPost>
{
    public ScheduleChannelPostValidator(TimeProvider clock)
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Html).Must(html => html is null || !html.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.SendAt).Must(at => at > clock.GetUtcNow()).WithErrorCode("send_at_invalid");
        // A reply has no subject and is no announcement.
        RuleFor(request => request.Subject).Null().When(request => request.PostId is not null).WithErrorCode("post_subject_invalid");
        RuleFor(request => request.AnnouncementColor).Null().When(request => request.PostId is not null).WithErrorCode("announcement_invalid");
        RuleFor(request => request.AnnouncementImageId).Null().When(request => request.PostId is not null).WithErrorCode("announcement_invalid");
        RuleFor(request => request.AlsoToChannel).Equal(false).When(request => request.PostId is null).WithErrorCode("message_invalid");
        RuleFor(request => request.Importance).Equal(MessageImportance.Normal).When(request => request.PostId is not null).WithErrorCode("message_invalid");
        RuleFor(request => request.RepliesLimited).Equal(false).When(request => request.PostId is not null).WithErrorCode("message_invalid");
    }
}

public sealed class UpdateScheduledPostValidator : AbstractValidator<UpdateScheduledPost>
{
    public UpdateScheduledPostValidator(TimeProvider clock)
    {
        RuleFor(request => request.Id).NotEmpty();
        RuleFor(request => request.Html).Must(html => html is null || !html.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.SendAt).Must(at => at > clock.GetUtcNow()).WithErrorCode("send_at_invalid");
    }
}

public sealed class SendScheduledPostNowValidator : AbstractValidator<SendScheduledPostNow>
{
    public SendScheduledPostNowValidator() => RuleFor(request => request.Id).NotEmpty();
}

public sealed class DeleteScheduledPostValidator : AbstractValidator<DeleteScheduledPost>
{
    public DeleteScheduledPostValidator() => RuleFor(request => request.Id).NotEmpty();
}

/// <summary>The requests a scheduled row becomes, and the checks made when it is scheduled or changed. They are made again by those very
/// requests when it is sent.</summary>
public sealed class ScheduledPosts(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, IUserEventPublisher events, TimeProvider clock)
{
    /// <summary>What the row becomes: a reply when it waits in a post, otherwise a new post.</summary>
    public static IBaseRequest RequestOf(ScheduledMessage row, ScheduledDraft draft, string? dlpOverrideReason)
    {
        var post = draft.Post ?? new ScheduledPostDraft();
        return row.ConversationId != row.ChannelId
            ? new ReplyToChannelPost(row.TeamId!.Value, row.ChannelId!.Value, row.ConversationId, row.ClientMessageId, draft.Text, draft.Html, post.AttachmentIds,
                DlpOverrideReason: dlpOverrideReason, AlsoToChannel: post.AlsoToChannel)
            : new CreateChannelPost(row.TeamId!.Value, row.ChannelId!.Value, row.ClientMessageId, post.Subject, draft.Text, draft.Html, post.AnnouncementColor,
                post.AttachmentIds, DlpOverrideReason: dlpOverrideReason, AnnouncementImageId: post.AnnouncementImageId,
                RepliesLimited: post.RepliesLimited, Importance: draft.Importance);
    }

    /// <summary>Refuses now what would be refused for certain later: no right to write here, a post that is gone, a body or files that
    /// cannot be sent.</summary>
    public async Task RequireSendableAsync(ScheduledMessage row, ScheduledDraft draft, CancellationToken ct)
    {
        switch (RequestOf(row, draft, null))
        {
            case ReplyToChannelPost reply:
                await new ReplyToChannelPostValidator().ValidateAndThrowAsync(reply, ct);
                break;
            case CreateChannelPost create:
                await new CreateChannelPostValidator().ValidateAndThrowAsync(create, ct);
                break;
        }

        var (teamId, channelId) = (row.TeamId!.Value, row.ChannelId!.Value);
        var reply2 = row.ConversationId != channelId;
        var (_, channel) = await access.RequireChannelAsync(teamId, channelId, write: true, ct);
        await access.RequireMayWriteAsync(teamId, channel, reply2, ct);
        if (reply2)
        {
            await access.RequireMayReplyAsync(channel, await access.RequirePostAsync(teamId, channelId, row.ConversationId, ct), ct);
            if (draft.Post?.AlsoToChannel == true)
            {
                if (channel.Layout != ChannelLayout.Threads)
                {
                    throw AppException.BadRequest("thread_and_channel_needs_threads");
                }

                await access.RequireMayWriteAsync(teamId, channel, reply: false, ct);
            }
        }

        var files = draft.Post?.AttachmentIds ?? [];
        if (files.Count > MessageLimits.MaxAttachments || files.Distinct().Count() != files.Count
            || await SendableFiles(channelId).CountAsync(file => files.Contains(file.Id), ct) != files.Count)
        {
            throw AppException.BadRequest("attachments_invalid");
        }

        if (draft.Post?.AnnouncementImageId is { } imageId
            && !await SendableFiles(channelId).AnyAsync(file => file.Id == imageId && file.Inline && file.ContentType.StartsWith("image/"), ct))
        {
            throw AppException.BadRequest("announcement_image_invalid");
        }
    }

    /// <summary>The caller's own finished uploads to the channel that are in no message yet.</summary>
    private IQueryable<FileItem> SendableFiles(Guid channelId) => db.Files.AsNoTracking().Where(file => file.ChannelId == channelId
        && file.ConversationId == channelId && file.UploadedBy == currentUser.UserId && file.Status == FileStatus.Ready && file.LibraryAt == null
        && file.VersionOf == null && !db.Attachments.Any(attachment => attachment.FileId == file.Id));

    /// <summary>The writer's other windows and devices read the list again.</summary>
    public Task PublishChangedAsync(CancellationToken ct) => events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId,
        "channel.scheduled.changed", JsonSerializer.SerializeToElement(new { }), clock.GetUtcNow()), ct);

    public async Task<IReadOnlyList<ScheduledPostDto>> ToDtosAsync(IReadOnlyList<ScheduledMessage> rows, CancellationToken ct)
    {
        const int maxTitle = 80;
        var channelIds = rows.Select(row => row.ChannelId!.Value).Distinct().ToList();
        // Names only of what the writer still reads: a channel they were taken out of may have another name since.
        var places = await (from channel in ChannelReaders.Readable(db, currentUser.UserId)
                            join team in db.Teams on channel.TeamId equals team.Id
                            where channelIds.Contains(channel.Id)
                            select new { channel.Id, Channel = channel.Name, Team = team.Name }).ToDictionaryAsync(item => item.Id, ct);
        var postIds = rows.Where(row => row.ConversationId != row.ChannelId && places.ContainsKey(row.ChannelId!.Value)).Select(row => row.ConversationId).Distinct().ToList();
        var posts = await db.Conversations.AsNoTracking().Where(post => postIds.Contains(post.Id)).Select(post => new
        {
            post.Id, post.Title,
            First = db.Messages.Where(message => message.ConversationId == post.Id && message.Sequence == 1).Select(message => message.BodyText).FirstOrDefault(),
        }).ToDictionaryAsync(post => post.Id, ct);
        var drafts = rows.ToDictionary(row => row.Id, row => JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!);
        var fileIds = drafts.Values.SelectMany(draft => draft.Post?.AttachmentIds ?? []).Distinct().ToList();
        var files = await db.Files.AsNoTracking().Where(file => fileIds.Contains(file.Id) && file.UploadedBy == currentUser.UserId)
            .ToDictionaryAsync(file => file.Id, file => file.Name, ct);
        return rows.Select(row =>
        {
            var draft = drafts[row.Id];
            var place = places.GetValueOrDefault(row.ChannelId!.Value);
            var post = posts.GetValueOrDefault(row.ConversationId);
            var title = string.IsNullOrWhiteSpace(post?.Title) ? post?.First?.ReplaceLineEndings(" ").Trim() : post.Title;
            return new ScheduledPostDto(row.Id, row.TeamId!.Value, row.ChannelId!.Value, row.ConversationId == row.ChannelId ? null : row.ConversationId,
                place?.Team, place?.Channel, string.IsNullOrEmpty(title) ? null : title.Length > maxTitle ? title[..maxTitle] : title,
                draft.Post?.Subject, draft.Text, draft.Html, row.SendAt, row.Status, row.FailureCode,
                row.FailureCode is { } code ? JsonStringLocalizerFactory.Get("error." + code, CultureInfo.CurrentUICulture) : null,
                draft.Post?.AnnouncementColor,
                [.. (draft.Post?.AttachmentIds ?? []).Where(files.ContainsKey).Select(id => new DraftFileDto(id, files[id]))],
                draft.Post?.AlsoToChannel == true, draft.Post?.RepliesLimited == true, draft.Importance);
        }).ToList();
    }
}

public sealed class GetMyScheduledPostsHandler(BlueChatDbContext db, ICurrentUser currentUser, ScheduledPosts scheduled)
    : IRequestHandler<GetMyScheduledPosts, IReadOnlyList<ScheduledPostDto>>
{
    public async Task<IReadOnlyList<ScheduledPostDto>> Handle(GetMyScheduledPosts request, CancellationToken ct)
    {
        // Also those in channels the writer no longer reads: what was not sent stays theirs to see and delete.
        var rows = await db.ScheduledMessages.AsNoTracking().Where(row => row.SenderId == currentUser.UserId && row.ChannelId != null
                && (row.Status == ScheduledMessageStatus.Pending || row.Status == ScheduledMessageStatus.Failed))
            .OrderBy(row => row.SendAt).ToListAsync(ct);
        return rows.Count == 0 ? [] : await scheduled.ToDtosAsync(rows, ct);
    }
}

public sealed class ScheduleChannelPostHandler(BlueChatDbContext db, ICurrentUser currentUser, ScheduledPosts scheduled)
    : IRequestHandler<ScheduleChannelPost, ScheduledPostDto>
{
    public async Task<ScheduledPostDto> Handle(ScheduleChannelPost request, CancellationToken ct)
    {
        var draft = new ScheduledDraft(request.Text, request.Importance, null, request.Html, new ScheduledPostDraft(
            string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject.Trim(), request.AnnouncementColor, request.AnnouncementImageId,
            request.AttachmentIds is { Count: > 0 } files ? files : null, request.AlsoToChannel, request.RepliesLimited));
        var row = new ScheduledMessage
        {
            TeamId = request.TeamId, ChannelId = request.ChannelId, ConversationId = request.PostId ?? request.ChannelId, SenderId = currentUser.UserId,
            SendAt = request.SendAt.ToUniversalTime(), Draft = JsonSerializer.Serialize(draft, ScheduledDraft.Json),
        };
        await scheduled.RequireSendableAsync(row, draft, ct);
        db.ScheduledMessages.Add(row);
        await db.SaveChangesAsync(ct);
        await scheduled.PublishChangedAsync(ct);
        return (await scheduled.ToDtosAsync([row], ct)).Single();
    }
}

public sealed class UpdateScheduledPostHandler(BlueChatDbContext db, ICurrentUser currentUser, ScheduledPosts scheduled)
    : IRequestHandler<UpdateScheduledPost, ScheduledPostDto>
{
    public async Task<ScheduledPostDto> Handle(UpdateScheduledPost request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await ScheduledRules.LockUnsentAsync(db, currentUser, request.Id, ct, inChannel: true);
        var draft = JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!;
        var subject = row.ConversationId != row.ChannelId || string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject.Trim();
        draft = draft with { Text = request.Text, Html = request.Html, Post = (draft.Post ?? new ScheduledPostDraft()) with { Subject = subject } };
        await scheduled.RequireSendableAsync(row, draft, ct);
        row.Draft = JsonSerializer.Serialize(draft, ScheduledDraft.Json);
        row.SendAt = request.SendAt.ToUniversalTime();
        row.Status = ScheduledMessageStatus.Pending;
        row.FailureCode = null;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await scheduled.PublishChangedAsync(ct);
        return (await scheduled.ToDtosAsync([row], ct)).Single();
    }
}

public sealed class SendScheduledPostNowHandler(BlueChatDbContext db, ICurrentUser currentUser, ScheduledSender sender, ScheduledPosts scheduled)
    : IRequestHandler<SendScheduledPostNow, Guid>
{
    public async Task<Guid> Handle(SendScheduledPostNow request, CancellationToken ct)
    {
        // The lock keeps the send worker and a second press away while it goes; a refusal leaves the row as it was.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var row = await ScheduledRules.LockUnsentAsync(db, currentUser, request.Id, ct, inChannel: true);
            await sender.DeliverAsync(row, request.DlpOverrideReason, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            await scheduled.PublishChangedAsync(ct);
            return row.SentMessageId!.Value;
        }
    }
}

public sealed class DeleteScheduledPostHandler(BlueChatDbContext db, ICurrentUser currentUser, ScheduledPosts scheduled) : IRequestHandler<DeleteScheduledPost>
{
    public async Task Handle(DeleteScheduledPost request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await ScheduledRules.LockUnsentAsync(db, currentUser, request.Id, ct, inChannel: true);
        row.Status = ScheduledMessageStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await scheduled.PublishChangedAsync(ct);
    }
}

/// <summary>Sends through the requests of a post or reply written now, so membership, archiving, moderation, data loss prevention and
/// mentions are judged at that moment.</summary>
public sealed class ScheduledPostSender(BlueChatDbContext db, ICurrentUser currentUser, ISender mediator) : IScheduledPostSender
{
    public async Task<Guid> SendAsync(ScheduledMessage row, ScheduledDraft draft, string? dlpOverrideReason, CancellationToken ct)
    {
        try
        {
            return await mediator.Send(ScheduledPosts.RequestOf(row, draft, dlpOverrideReason), ct) switch
            {
                ChannelPostDto post => post.Post.Id,
                MessageDto reply => reply.Id,
                _ => throw new InvalidOperationException("Unexpected answer to a scheduled post."),
            };
        }
        catch (Exception error) when (error is AppException or ValidationException)
        {
            // Sent by a server that stopped before it could say so, and refused now (the writer has left since): it is sent.
            db.ChangeTracker.Clear();
            var sent = await db.Messages.AsNoTracking().Where(message => message.SenderId == currentUser.UserId && message.ClientMessageId == row.ClientMessageId)
                .Select(message => (Guid?)message.Id).FirstOrDefaultAsync(ct);
            if (sent is { } id)
            {
                return id;
            }

            if (error is AppException)
            {
                throw;
            }

            throw AppException.BadRequest("message_invalid");
        }
    }
}
