using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Application.Features.Chat;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>What the caller has written in a channel and not sent (T-943): a new post when <c>PostId</c> is null, otherwise a reply in that
/// post. <c>PostTitle</c> is the post's subject, or the start of its text. <c>Files</c> are the attached files still there to send; colour, banner
/// image and <c>AlsoIn</c> (the other channels it goes to) are what was chosen for a new post (T-966).</summary>
public sealed record ChannelDraftDto(Guid TeamId, Guid ChannelId, Guid? PostId, string TeamName, string ChannelName, string? PostTitle,
    string? Subject, string Text, string? Html, DateTimeOffset UpdatedAt, IReadOnlyList<DraftFileDto>? Files = null, string? AnnouncementColor = null,
    DraftFileDto? Banner = null, IReadOnlyList<Guid>? AlsoIn = null, bool RepliesLimited = false,
    MessageImportance Importance = MessageImportance.Normal);

public sealed record DraftFileDto(Guid Id, string Name);

public sealed record GetMyChannelDrafts : IRequest<IReadOnlyList<ChannelDraftDto>>;

/// <summary>Saves the draft; without text, subject and files it is removed. <c>Device</c> and <c>Revision</c> work as for chats
/// (<see cref="SaveDraft"/>): a save of the same device that is not newer than what the server holds is ignored.</summary>
public sealed record SaveChannelDraft(Guid TeamId, Guid ChannelId, Guid? PostId, string? Subject, string Text, string? Html = null,
    long Revision = 0, string? Device = null, IReadOnlyList<Guid>? FileIds = null, string? AnnouncementColor = null, Guid? BannerFileId = null,
    IReadOnlyList<Guid>? AlsoIn = null, bool RepliesLimited = false, MessageImportance Importance = MessageImportance.Normal) : IRequest;

public sealed class SaveChannelDraftValidator : AbstractValidator<SaveChannelDraft>
{
    private const int MaxAlsoIn = 200;

    public SaveChannelDraftValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.Subject).MaximumLength(200).Must(subject => subject is null || !subject.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.Text).NotNull().MaximumLength(20_000).Must(text => !text.Contains('\0')).WithErrorCode("message_invalid");
        // Kept as typed for the editor to reopen; it is sanitised only when it becomes a post.
        RuleFor(request => request.Html).MaximumLength(BlueChat.Infrastructure.Chat.MessageContent.MaxHtmlLength)
            .Must(html => html is null || !html.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.FileIds).Must(files => files is null || files.Count <= MessageLimits.MaxAttachments).WithErrorCode("attachments_invalid");
        RuleFor(request => request.AnnouncementColor).Must(color => color is null || AnnouncementColors.All.Contains(color)).WithErrorCode("announcement_invalid");
        RuleFor(request => request.AlsoIn).Must(channels => channels is null || channels.Count <= MaxAlsoIn).WithErrorCode("message_invalid");
        RuleFor(request => request.Device).MaximumLength(Drafts.MaxDeviceLength).WithErrorCode("message_invalid");
        ChannelPostValidation.Importance(this, request => request.Importance);
        RuleFor(request => request.Revision).GreaterThanOrEqualTo(0).WithErrorCode("message_invalid");
    }
}

public sealed class GetMyChannelDraftsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyChannelDrafts, IReadOnlyList<ChannelDraftDto>>
{
    private const int MaxTitle = 80;

    public async Task<IReadOnlyList<ChannelDraftDto>> Handle(GetMyChannelDrafts request, CancellationToken ct)
    {
        // Only channels the person still reads.
        var rows = await (
            from draft in db.ChannelDrafts.AsNoTracking()
            join channel in ChannelReaders.Readable(db, currentUser.UserId) on draft.ChannelId equals channel.Id
            join team in db.Teams on channel.TeamId equals team.Id
            where draft.UserId == currentUser.UserId
            orderby draft.UpdatedAt descending
            select new { Draft = draft, TeamId = team.Id, TeamName = team.Name, ChannelName = channel.Name }).ToListAsync(ct);
        var written = rows.Select(row => new { Row = row, Body = JsonSerializer.Deserialize<Drafts.Body>(row.Draft.Body, Drafts.Json)! })
            .Where(item => !Drafts.IsBlank(item.Body)).ToList();
        var postIds = written.Where(item => item.Row.Draft.PostId != Guid.Empty).Select(item => item.Row.Draft.PostId).Distinct().ToList();
        var posts = postIds.Count == 0 ? [] : await db.Conversations.AsNoTracking().Where(post => postIds.Contains(post.Id))
            .Select(post => new
            {
                post.Id, post.Title,
                First = db.Messages.Where(message => message.ConversationId == post.Id && message.Sequence == 1).Select(message => message.BodyText).FirstOrDefault(),
            }).ToDictionaryAsync(post => post.Id, ct);
        // Only files that can still be sent from there: the writer's own finished uploads to that channel, not in a message yet.
        var fileIds = written.SelectMany(item => (item.Body.Files ?? []).Concat(item.Body.Banner is { } banner ? [banner] : [])).Distinct().ToList();
        var files = fileIds.Count == 0 ? [] : await db.Files.AsNoTracking().Where(file => fileIds.Contains(file.Id) && file.UploadedBy == currentUser.UserId
                && file.Status == FileStatus.Ready && file.LibraryAt == null && file.VersionOf == null && file.ChannelId != null && file.ConversationId == file.ChannelId
                && !db.Attachments.Any(attachment => attachment.FileId == file.Id))
            .ToDictionaryAsync(file => file.Id, file => new { file.Name, file.ChannelId }, ct);
        DraftFileDto? Sendable(Guid? id, Guid channelId) =>
            id is { } fileId && files.TryGetValue(fileId, out var file) && file.ChannelId == channelId ? new DraftFileDto(fileId, file.Name) : null;
        // A reply to a post that is gone has nowhere to go.
        return written.Where(item => item.Row.Draft.PostId == Guid.Empty || posts.ContainsKey(item.Row.Draft.PostId)).Select(item =>
        {
            var post = item.Row.Draft.PostId == Guid.Empty ? null : posts[item.Row.Draft.PostId];
            var title = string.IsNullOrWhiteSpace(post?.Title) ? post?.First?.ReplaceLineEndings(" ").Trim() : post.Title;
            return new ChannelDraftDto(item.Row.TeamId, item.Row.Draft.ChannelId, post?.Id, item.Row.TeamName, item.Row.ChannelName,
                string.IsNullOrEmpty(title) ? null : title.Length > MaxTitle ? title[..MaxTitle] : title,
                item.Body.Subject, item.Body.Text, item.Body.Html, item.Row.Draft.UpdatedAt,
                [.. (item.Body.Files ?? []).Select(id => Sendable(id, item.Row.Draft.ChannelId)).OfType<DraftFileDto>()], item.Body.Color,
                Sendable(item.Body.Banner, item.Row.Draft.ChannelId), item.Body.AlsoIn, item.Body.RepliesLimited, item.Body.Importance);
        }).Where(draft => !string.IsNullOrWhiteSpace(draft.Text) || !string.IsNullOrWhiteSpace(draft.Subject) || draft.Files is { Count: > 0 }).ToList();
    }
}

/// <summary>One draft per person and place, kept on the server so it follows them to every device; announced as
/// <c>channel.draft.changed</c> to their own sessions.</summary>
public sealed class SaveChannelDraftHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, IUserEventPublisher events,
    TimeProvider clock) : IRequestHandler<SaveChannelDraft>
{
    public async Task Handle(SaveChannelDraft request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        if (request.PostId is { } replyTo)
        {
            await access.RequirePostAsync(request.TeamId, request.ChannelId, replyTo, ct);
        }

        var postId = request.PostId ?? Guid.Empty;
        // One save at a time per place, as for chats.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, $"draft:{request.ChannelId:N}:{postId:N}", ct);
        var draft = await db.ChannelDrafts.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ChannelId == request.ChannelId
            && item.PostId == postId, ct);
        var current = draft is null ? null : JsonSerializer.Deserialize<Drafts.Body>(draft.Body, Drafts.Json);
        if (current is not null && Drafts.IsStale(current, request.Device, request.Revision))
        {
            return;
        }

        var next = new Drafts.Body(request.Text, null, request.Importance, request.Html, Drafts.Remember(current?.Seen, request.Device, request.Revision),
            string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject, request.FileIds is { Count: > 0 } files ? [.. files.Distinct()] : null,
            request.AnnouncementColor, request.BannerFileId, request.AlsoIn is { Count: > 0 } channels ? [.. channels.Distinct()] : null, request.RepliesLimited);
        if (Drafts.IsBlank(next))
        {
            if (draft is null && request.Device is null)
            {
                return;
            }

            // An emptied row stays and remembers the revisions, so a late save of older text is refused.
            next = next with { Text = "", Html = null, Color = null, Banner = null, AlsoIn = null, RepliesLimited = false, Importance = MessageImportance.Normal };
        }

        if (draft is null)
        {
            draft = new ChannelDraft { UserId = currentUser.UserId, ChannelId = request.ChannelId, PostId = postId };
            db.ChannelDrafts.Add(draft);
        }

        draft.Body = JsonSerializer.Serialize(next, Drafts.Json);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "channel.draft.changed",
            JsonSerializer.SerializeToElement(new { channelId = request.ChannelId, postId = request.PostId }), clock.GetUtcNow()), ct);
    }
}
