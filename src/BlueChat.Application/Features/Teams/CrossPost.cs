using System.Security.Cryptography;
using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Posts one message in several channels at once (T-080). Microsoft: "Choose the channels you want to post in";
/// "You can post only in channels where you are a member"; "You can cross-post only in channels where you have permission to
/// post. Channel moderation settings may restrict posting"; the message "is posted to all selected channels"
/// (support.microsoft.com/en-us/teams/teams-channels/cross-post-a-channel-conversation-in-microsoft-teams, read 2026-11-29).
/// Each channel gets its own post with its own replies. Every channel is checked before anything is posted; the limit of 20
/// channels is BlueChat's own (Microsoft does not state one). An announcement goes too (T-1003): "You can cross-post an announcement or message
/// to share it across multiple channels at once" (learn.microsoft.com/en-us/training/modules/collaborate-teams-channels-microsoft-teams/
/// 2-communicate-channels, updated 2026-10-26, read 2026-12-26); its banner image, uploaded to one of the channels, is copied to each of the
/// others, so that exactly the readers of a channel see the image there. No page says that attached files go along: they do not.</summary>
public sealed record CrossPostChannels(Guid ClientMessageId, IReadOnlyList<ChannelRef> Channels, string? Subject, string Text, string? Html,
    bool RepliesLimited = false, MessageImportance Importance = MessageImportance.Normal, string? AnnouncementColor = null, Guid? AnnouncementImageId = null)
    : IRequest<IReadOnlyList<ChannelPostDto>>;

public sealed record ChannelRef(Guid TeamId, Guid ChannelId);

/// <summary>The channels a post is in (itself and its cross-post copies), for its author to edit (T-080).</summary>
public sealed record GetCrossPostChannels(Guid TeamId, Guid ChannelId, Guid PostId) : IRequest<IReadOnlyList<ChannelRef>>;

/// <summary>
/// Adds and removes channels of a post by editing it (T-080). Microsoft: "You can also add or remove channels. To add a channel,
/// select [+] and choose a channel. To remove a channel, select X next to the channel name"; "You can turn any existing post into a
/// cross-post by selecting Actions and apps > Post in other channels" (same page, read 2026-12-06). Only the author, only text
/// posts. An added channel gets a copy of the post's subject, text and banner (not its files); a removed channel's post is deleted (its
/// replies stay, as when the author deletes a post). Every added channel is checked before anything changes.
/// </summary>
public sealed record SetCrossPostChannels(Guid TeamId, Guid ChannelId, Guid PostId, IReadOnlyList<ChannelRef> Channels) : IRequest<IReadOnlyList<ChannelRef>>;

public sealed class SetCrossPostChannelsValidator : AbstractValidator<SetCrossPostChannels>
{
    public SetCrossPostChannelsValidator()
    {
        RuleFor(request => request.Channels).NotNull()
            .Must(channels => channels.Count is >= 1 and <= CrossPostLimits.MaxChannels
                && channels.All(channel => channel.TeamId != Guid.Empty && channel.ChannelId != Guid.Empty)
                && channels.Select(channel => channel.ChannelId).Distinct().Count() == channels.Count)
            .WithErrorCode("crosspost_channels_invalid");
    }
}

internal static class CrossPosts
{
    /// <summary>The live posts of a cross-post by its author, with their first message.</summary>
    public static async Task<List<(Conversation Post, ChatMessage Root)>> GroupAsync(BlueChatDbContext db, Conversation post, Guid author, CancellationToken ct)
    {
        var posts = post.CrossPostId is { } group
            ? await db.Conversations.AsNoTracking().Where(item => item.CrossPostId == group && item.Type == ConversationType.ChannelThread).ToListAsync(ct)
            : [post];
        var ids = posts.Select(item => item.Id).ToList();
        var roots = await db.Messages.AsNoTracking().Where(message => ids.Contains(message.ConversationId) && message.Sequence == 1
            && message.SenderId == author && message.DeletedAt == null).ToListAsync(ct);
        return posts.Join(roots, item => item.Id, root => root.ConversationId, (item, root) => (item, root)).OrderBy(pair => pair.root.CreatedAt).ToList();
    }

    public static async Task<(Conversation Post, ChatMessage Root)> RequireOwnAsync(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access,
        Guid teamId, Guid channelId, Guid postId, CancellationToken ct)
    {
        var post = await access.RequirePostAsync(teamId, channelId, postId, ct);
        var root = await db.Messages.AsNoTracking().FirstOrDefaultAsync(message => message.ConversationId == post.Id && message.Sequence == 1, ct);
        if (root is null || root.SenderId != currentUser.UserId || root.Kind != MessageKind.Text || root.DeletedAt is not null)
        {
            throw AppException.Forbidden("message_not_own");
        }

        return (post, root);
    }
}

public sealed class GetCrossPostChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access)
    : IRequestHandler<GetCrossPostChannels, IReadOnlyList<ChannelRef>>
{
    public async Task<IReadOnlyList<ChannelRef>> Handle(GetCrossPostChannels request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var (post, _) = await CrossPosts.RequireOwnAsync(db, currentUser, access, request.TeamId, request.ChannelId, request.PostId, ct);
        return (await CrossPosts.GroupAsync(db, post, currentUser.UserId, ct)).Select(pair => new ChannelRef(pair.Post.TeamId!.Value, pair.Post.ChannelId!.Value)).ToList();
    }
}

public sealed class SetCrossPostChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, FileUploads uploads,
    ISender mediator)
    : IRequestHandler<SetCrossPostChannels, IReadOnlyList<ChannelRef>>
{
    public async Task<IReadOnlyList<ChannelRef>> Handle(SetCrossPostChannels request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        var (post, root) = await CrossPosts.RequireOwnAsync(db, currentUser, access, request.TeamId, request.ChannelId, request.PostId, ct);
        var current = await CrossPosts.GroupAsync(db, post, currentUser.UserId, ct);
        var added = request.Channels.Where(channel => current.All(pair => pair.Post.ChannelId != channel.ChannelId)).ToList();
        var removed = current.Where(pair => request.Channels.All(channel => channel.ChannelId != pair.Post.ChannelId)).ToList();
        foreach (var target in added)
        {
            var (_, channel) = await access.RequireChannelAsync(target.TeamId, target.ChannelId, write: true, ct);
            await access.RequireMayWriteAsync(target.TeamId, channel, reply: false, ct);
        }

        // Each channel needs a banner image of its own; without the file the colour shows.
        var banner = post.AnnouncementImageId is { } imageId && added.Count > 0
            ? await db.Files.AsNoTracking().FirstOrDefaultAsync(file => file.Id == imageId && file.Status == FileStatus.Ready, ct) : null;
        var banners = new Dictionary<Guid, Guid>();
        foreach (var target in added.Where(_ => banner is not null))
        {
            banners[target.ChannelId] = (await uploads.CopyIntoChannelAsync(banner!, target.TeamId, target.ChannelId, ct)).Id;
        }

        // A post that was alone becomes a cross-post: the group is named after it.
        var group = post.CrossPostId ?? post.Id;
        if (post.CrossPostId is null)
        {
            await db.Conversations.Where(item => item.Id == post.Id).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.CrossPostId, group), ct);
        }

        foreach (var target in added)
        {
            await mediator.Send(new CreateChannelPost(target.TeamId, target.ChannelId, Guid.CreateVersion7(), post.Title, root.BodyText, root.BodyHtml,
                post.AnnouncementColor, AnnouncementImageId: banners.TryGetValue(target.ChannelId, out var own) ? own : null, CrossPostId: group, RepliesLimited: post.RepliesLimited, Importance: root.Importance), ct);
        }

        foreach (var (gone, goneRoot) in removed)
        {
            await mediator.Send(new SetChannelMessageDeleted(gone.TeamId!.Value, gone.ChannelId!.Value, gone.Id, goneRoot.Id, true), ct);
            await db.Conversations.Where(item => item.Id == gone.Id).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.CrossPostId, (Guid?)null), ct);
        }

        var after = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == post.Id, ct);
        return (await CrossPosts.GroupAsync(db, after, currentUser.UserId, ct))
            .Select(pair => new ChannelRef(pair.Post.TeamId!.Value, pair.Post.ChannelId!.Value)).ToList();
    }
}

public static class CrossPostLimits
{
    public const int MaxChannels = 20;

    /// <summary>The client message id of the copy in one channel: stable, so repeating the whole request makes no new posts.</summary>
    public static Guid CopyId(Guid clientMessageId, Guid channelId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"crosspost:{clientMessageId:N}:{channelId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

public sealed class CrossPostChannelsValidator : AbstractValidator<CrossPostChannels>
{
    public CrossPostChannelsValidator()
    {
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Channels).NotNull()
            .Must(channels => channels.Count is >= 2 and <= CrossPostLimits.MaxChannels
                && channels.All(channel => channel.TeamId != Guid.Empty && channel.ChannelId != Guid.Empty)
                && channels.Select(channel => channel.ChannelId).Distinct().Count() == channels.Count)
            .WithErrorCode("crosspost_channels_invalid");
        RuleFor(request => request.Subject)
            .Must(subject => subject is null || (subject.Trim().Length <= ChannelPostLimits.MaxSubject && !subject.Any(char.IsControl)))
            .WithErrorCode("post_subject_invalid");
        ChannelPostValidation.Body(this, request => request.Text, request => request.Html);
        ChannelPostValidation.Importance(this, request => request.Importance);
        ChannelPostValidation.Announcement(this, request => request.Subject, request => request.AnnouncementColor, request => request.AnnouncementImageId);
    }
}

public sealed class CrossPostChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, FileUploads uploads, ISender mediator)
    : IRequestHandler<CrossPostChannels, IReadOnlyList<ChannelPostDto>>
{
    public async Task<IReadOnlyList<ChannelPostDto>> Handle(CrossPostChannels request, CancellationToken ct)
    {
        foreach (var target in request.Channels)
        {
            var (_, channel) = await access.RequireChannelAsync(target.TeamId, target.ChannelId, write: true, ct);
            await access.RequireMayWriteAsync(target.TeamId, channel, reply: false, ct);
        }

        // The copies share a group id derived from the request, so a repeated request joins the same group.
        var group = CrossPostLimits.CopyId(request.ClientMessageId, Guid.Empty);
        var banners = await BannersAsync(request, ct);
        var posts = new List<ChannelPostDto>();
        foreach (var target in request.Channels)
        {
            posts.Add(await mediator.Send(new CreateChannelPost(target.TeamId, target.ChannelId, CrossPostLimits.CopyId(request.ClientMessageId, target.ChannelId),
                request.Subject, request.Text, request.Html, request.AnnouncementColor,
                AnnouncementImageId: banners.TryGetValue(target.ChannelId, out var banner) ? banner : null, CrossPostId: group, RepliesLimited: request.RepliesLimited,
                Importance: request.Importance), ct));
        }

        return posts;
    }

    /// <summary>The banner image for each channel that has no post of this request yet: the uploaded one where it was uploaded, a copy
    /// elsewhere. All are made before anything is posted.</summary>
    private async Task<Dictionary<Guid, Guid>> BannersAsync(CrossPostChannels request, CancellationToken ct)
    {
        var banners = new Dictionary<Guid, Guid>();
        if (request.AnnouncementImageId is not { } imageId)
        {
            return banners;
        }

        var copies = request.Channels.ToDictionary(channel => channel.ChannelId, channel => CrossPostLimits.CopyId(request.ClientMessageId, channel.ChannelId));
        var copyIds = copies.Values.ToList();
        var sent = await db.Messages.AsNoTracking().Where(message => message.SenderId == currentUser.UserId && copyIds.Contains(message.ClientMessageId))
            .Select(message => message.ClientMessageId).ToListAsync(ct);
        var image = await db.Files.AsNoTracking().FirstOrDefaultAsync(file => file.Id == imageId && file.UploadedBy == currentUser.UserId
            && file.Status == FileStatus.Ready && file.Inline && file.ContentType.StartsWith("image/"), ct);
        // Not used by a post yet, unless it is this request's own, which is being repeated.
        if (image?.ChannelId is not { } home || !copies.TryGetValue(home, out var homeCopy) || (image.ConversationId != home && !sent.Contains(homeCopy)))
        {
            throw AppException.BadRequest("announcement_image_invalid");
        }

        foreach (var target in request.Channels.Where(target => !sent.Contains(copies[target.ChannelId])))
        {
            banners[target.ChannelId] = target.ChannelId == home ? imageId : (await uploads.CopyIntoChannelAsync(image, target.TeamId, target.ChannelId, ct)).Id;
        }

        return banners;
    }
}
