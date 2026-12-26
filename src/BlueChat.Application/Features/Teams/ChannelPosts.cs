using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A post of a channel with its newest replies (docs/00 D19): message 1 of the post's conversation is the post.
/// <c>AnnouncementColor</c> is set for an announcement (T-079), whose headline is <c>Subject</c>. <c>ForwardingOff</c>: the team's label or
/// the meeting the post announces keeps its messages from being forwarded (T-980).
/// <c>RepliesLimited</c>: only its writer and the channel's moderators may reply (T-987); <c>YouMayReply</c> whether that lets the caller.</summary>
public sealed record ChannelPostDto(Guid PostId, string? Subject, MessageDto Post, int ReplyCount, DateTimeOffset LastActivityAt,
    IReadOnlyList<MessageDto> Replies, string? AnnouncementColor = null, bool Following = false, Guid? MeetingId = null, bool MeetingLive = false,
    Guid? RepliedInPostId = null, Guid? CrossPostId = null, Guid? AnnouncementImageId = null, bool ForwardingOff = false,
    bool RepliesLimited = false, bool YouMayReply = true);

/// <summary>Announcement banner colours. Microsoft: announcements are "only in channels"; "type a headline", then "Color
/// scheme" or "Upload an image" (support.microsoft.com/en-us/teams/teams-channels/send-an-announcement-to-a-channel-in-microsoft-teams,
/// read 2026-11-29). BlueChat's own palette names; uploaded images wait for channel files (T-083).</summary>
public static class AnnouncementColors
{
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { "blue", "teal", "green", "amber", "red", "violet", "slate" };
}

public static class ChannelPostLimits
{
    public const int MaxSubject = 200;
    public const int LatestReplies = 2;
    public const int MaxPage = 50;
    public const int MaxThreadReplies = 500;
}

/// <summary>Posts of a channel, most recently active first; <c>Before</c> pages back by last activity, and <c>BeforeId</c> tells apart posts active
/// at the same moment, so none is left out between two pages (BUG-334).</summary>
public sealed record GetChannelPosts(Guid TeamId, Guid ChannelId, DateTimeOffset? Before, int Limit = 20, Guid? BeforeId = null) : IRequest<IReadOnlyList<ChannelPostDto>>;

/// <summary>One post with all its replies, oldest first (up to <see cref="ChannelPostLimits.MaxThreadReplies"/>).</summary>
public sealed record GetChannelPost(Guid TeamId, Guid ChannelId, Guid PostId) : IRequest<ChannelPostDto>;

/// <summary>Starts a post. Repeating the same <c>ClientMessageId</c> returns the post already made.</summary>
public sealed record CreateChannelPost(Guid TeamId, Guid ChannelId, Guid ClientMessageId, string? Subject, string Text, string? Html,
    string? AnnouncementColor = null, IReadOnlyList<Guid>? AttachmentIds = null, PollDraft? Poll = null, string? Card = null, string? Via = null,
    string? DlpOverrideReason = null, Guid? RepliedInPostId = null, IReadOnlyList<ForwardSource>? Forward = null, Guid? CrossPostId = null,
    Guid? AnnouncementImageId = null, bool ByApp = false, bool RepliesLimited = false,
    MessageImportance Importance = MessageImportance.Normal) : IRequest<ChannelPostDto>;

public sealed record ReplyToChannelPost(Guid TeamId, Guid ChannelId, Guid PostId, Guid ClientMessageId, string Text, string? Html,
    IReadOnlyList<Guid>? AttachmentIds = null, string? Card = null, string? Via = null, string? DlpOverrideReason = null, bool AlsoToChannel = false,
    bool ByApp = false) : IRequest<MessageDto>;

/// <summary>Files sent in a channel's posts and replies, newest first (the channel's Files tab, T-083).</summary>
/// <summary>The channel's files: at the top, those sent in posts and those put straight in without a folder; in a folder (T-083), its own.</summary>
public sealed record GetChannelFiles(Guid TeamId, Guid ChannelId, int Limit = 100, Guid? FolderId = null) : IRequest<IReadOnlyList<BlueChat.Application.Features.Files.SharedFileDto>>;

public sealed record EditChannelMessage(Guid TeamId, Guid ChannelId, Guid PostId, Guid MessageId, string Text, string? Html,
    string? DlpOverrideReason = null, MessageImportance? Importance = null) : IRequest<MessageDto>;

public sealed record SetChannelMessageDeleted(Guid TeamId, Guid ChannelId, Guid PostId, Guid MessageId, bool Deleted) : IRequest<MessageDto>;

public sealed record ReactToChannelMessage(Guid TeamId, Guid ChannelId, Guid PostId, Guid MessageId, string Emoji, bool Present) : IRequest<MessageDto>;

/// <summary>Saves or unsaves a channel message (T-027) for oneself: anyone who reads the channel may.</summary>
public sealed record SaveChannelMessage(Guid TeamId, Guid ChannelId, Guid PostId, Guid MessageId, bool Saved) : IRequest;

public sealed class SaveChannelMessageHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TimeProvider clock)
    : IRequestHandler<SaveChannelMessage>
{
    public async Task Handle(SaveChannelMessage request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var post = await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        // Every reader of the channel reads the whole post.
        var window = new ConversationMember { ConversationId = post.Id, UserId = currentUser.UserId, HistoryFromSequence = 0 };
        await SavedMessages.SetAsync(db, currentUser, clock, window, request.MessageId, request.Saved, ct);
    }
}

internal static class ChannelPostValidation
{
    /// <summary>A post is ordinary or important (T-997); urgent messages repeat their notice to the people of a chat, which a channel has not.</summary>
    public static void Importance<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, MessageImportance>> importance) =>
        validator.RuleFor(importance).Must(value => value is MessageImportance.Normal or MessageImportance.Important).WithErrorCode("message_invalid");

    /// <summary>An announcement has a headline and one of the palette's colours; an uploaded banner image belongs to one (its colour stays as the
    /// fallback).</summary>
    public static void Announcement<T>(AbstractValidator<T> validator, Func<T, string?> subject, Func<T, string?> color, Func<T, Guid?> image) =>
        validator.RuleFor(request => request).Must(request => color(request) is { } chosen
                ? AnnouncementColors.All.Contains(chosen) && !string.IsNullOrWhiteSpace(subject(request)) && image(request) != Guid.Empty
                : image(request) is null)
            .WithErrorCode("announcement_invalid");

    public static void Ids<T>(AbstractValidator<T> validator, Func<T, Guid> team, Func<T, Guid> channel)
    {
        validator.RuleFor(request => team(request)).NotEmpty();
        validator.RuleFor(request => channel(request)).NotEmpty();
    }

    /// <summary>The same body rules as a chat message: text up to 20 000 characters, never only spaces unless HTML or files are sent.</summary>
    public static void Body<T>(AbstractValidator<T> validator, Func<T, string> text, Func<T, string?> html, Func<T, IReadOnlyList<Guid>?>? files = null,
        Func<T, bool>? forwarding = null)
    {
        validator.RuleFor(request => text(request)).NotNull().MaximumLength(20_000).Must(value => !value.Contains('\0')).WithErrorCode("message_invalid");
        // A forward may go without a note, as in chats.
        validator.RuleFor(request => text(request)).Must(value => !string.IsNullOrWhiteSpace(value))
            .When(request => html(request) is null && (files?.Invoke(request) is not { Count: > 0 }) && forwarding?.Invoke(request) != true)
            .WithErrorCode("message_invalid");
        validator.RuleFor(request => html(request)).MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("message_invalid");
    }
}

public sealed class GetChannelPostsValidator : AbstractValidator<GetChannelPosts>
{
    public GetChannelPostsValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Limit).InclusiveBetween(1, ChannelPostLimits.MaxPage);
    }
}

public sealed class GetChannelPostValidator : AbstractValidator<GetChannelPost>
{
    public GetChannelPostValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
    }
}

public sealed class CreateChannelPostValidator : AbstractValidator<CreateChannelPost>
{
    public CreateChannelPostValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Subject)
            .Must(subject => subject is null || (subject.Trim().Length <= ChannelPostLimits.MaxSubject && !subject.Any(char.IsControl)))
            .WithErrorCode("post_subject_invalid");
        ChannelPostValidation.Body(this, request => request.Text, request => request.Html, request => request.AttachmentIds,
            forwarding: request => request.Forward is { Count: > 0 });
        ChannelPostValidation.Importance(this, request => request.Importance);
        // Forwarded to a channel (T-024): the same limits as forwarding to a chat.
        RuleFor(request => request.Forward).Must(sources => sources!.Count <= MessageLimits.MaxForwardedMessages
                && sources.All(source => source.ConversationId != Guid.Empty && source.MessageId != Guid.Empty))
            .When(request => request.Forward is not null).WithErrorCode("forward_source_invalid");
        ChannelPostValidation.Announcement(this, request => request.Subject, request => request.AnnouncementColor, request => request.AnnouncementImageId);
    }
}

public sealed class ReplyToChannelPostValidator : AbstractValidator<ReplyToChannelPost>
{
    public ReplyToChannelPostValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
        RuleFor(request => request.ClientMessageId).NotEmpty();
        ChannelPostValidation.Body(this, request => request.Text, request => request.Html, request => request.AttachmentIds);
    }
}

public sealed class EditChannelMessageValidator : AbstractValidator<EditChannelMessage>
{
    public EditChannelMessageValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
        ChannelPostValidation.Body(this, request => request.Text, request => request.Html);
        ChannelPostValidation.Importance(this, request => request.Importance ?? MessageImportance.Normal);
    }
}

public sealed class SetChannelMessageDeletedValidator : AbstractValidator<SetChannelMessageDeleted>
{
    public SetChannelMessageDeletedValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class ReactToChannelMessageValidator : AbstractValidator<ReactToChannelMessage>
{
    public ReactToChannelMessageValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
        RuleFor(request => request.Emoji).NotNull().Must(Reactions.IsValid).WithErrorCode("emoji_invalid");
    }
}

/// <summary>Who may read and write a channel's posts, the lazy member rows of posts, and the channel-wide notice.</summary>
public sealed class ChannelPostAccess(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
{
    /// <summary>Standard channels: every team member reads; members and owners write while the team is not archived.</summary>
    /// <summary>Moderation (T-081): may the caller start a post (<paramref name="reply"/> false) or reply here?</summary>
    public async Task RequireMayWriteAsync(Guid teamId, Channel channel, bool reply, CancellationToken ct, ChannelWriter writer = ChannelWriter.Person)
    {
        ChannelModeration.Parse(channel.Moderation).RequireMayWrite(await RoleInTeamAsync(teamId, ct), currentUser.UserId, reply, writer);
    }

    /// <summary>Who may reply to this post (T-987). Microsoft Learn "Communicate in channels" (learn.microsoft.com/en-us/training/modules/
    /// collaborate-teams-channels-microsoft-teams/2-communicate-channels, updated 2026-10-26, read 2026-12-26): "You can decide who can reply to
    /// your message. Select Everyone can reply and change it to You and moderators can reply". A connector or workflow answers for its owner and
    /// has no more right than they do; a bot is a writer of its own and may answer only below its own posts.</summary>
    public async Task RequireMayReplyAsync(Channel channel, Conversation post, CancellationToken ct, ChannelWriter writer = ChannelWriter.Person, string? via = null)
    {
        if (!post.RepliesLimited)
        {
            return;
        }

        var root = await db.Messages.AsNoTracking().Where(message => message.ConversationId == post.Id && message.Sequence == 1)
            .Select(message => new { message.SenderId, message.ByApp, message.Via }).FirstOrDefaultAsync(ct);
        var allowed = writer == ChannelWriter.Bot
            ? root is { ByApp: true } && root.SenderId == currentUser.UserId && root.Via == via
            : (root is { ByApp: false } && root.SenderId == currentUser.UserId) || await ModeratesAsync(channel, ct);
        if (!allowed)
        {
            throw AppException.Forbidden("post_replies_limited");
        }
    }

    /// <summary>Team owners and the moderators the channel names; in a private or shared channel its own owners.</summary>
    private async Task<bool> ModeratesAsync(Channel channel, CancellationToken ct) =>
        ChannelModeration.Parse(channel.Moderation).IsModerator(await RoleInTeamAsync(channel.TeamId, ct), currentUser.UserId)
        || (channel.Type != ChannelType.Standard && await db.ChannelMembers.AnyAsync(member => member.ChannelId == channel.Id
            && member.UserId == currentUser.UserId && member.Role == ChannelMemberRole.Owner, ct));

    /// <summary>Editing or deleting one's own channel messages (T-059): owners always; members and guests while the team allows it.</summary>
    public async Task RequireTeamMessageRightAsync(Team team, Func<TeamSettings, bool> right, CancellationToken ct)
    {
        if (await RoleInTeamAsync(team.Id, ct) != TeamMemberRole.Owner && !right(TeamSettings.Parse(team.Settings)))
        {
            throw AppException.Forbidden("team_permission_denied");
        }
    }

    /// <summary>The caller's role in the parent team; people of a shared channel outside it count as members.</summary>
    public async Task<TeamMemberRole> RoleInTeamAsync(Guid teamId, CancellationToken ct) =>
        await db.TeamMembers.Where(member => member.TeamId == teamId && member.UserId == currentUser.UserId)
            .Select(member => (TeamMemberRole?)member.Role).FirstOrDefaultAsync(ct) ?? TeamMemberRole.Member;

    /// <summary>Who a post or reply in <paramref name="channel"/> may mention (T-035, T-036, T-061): its readers, the tags of
    /// its team, @channel, and @team in standard channels (where the team's members are the readers). Owners always may use
    /// @team and @channel; members when the team settings allow it.</summary>
    public async Task<MentionScope> MentionScopeAsync(Team team, Channel channel, CancellationToken ct)
    {
        var readers = ChannelReaders.UserIds(db, channel);
        var people = await db.Users.AsNoTracking().Where(user => readers.Contains(user.Id))
            .Select(user => new { user.Id, user.DisplayName }).ToDictionaryAsync(user => user.Id, user => (string?)user.DisplayName, ct);
        var owner = await RoleInTeamAsync(team.Id, ct) == TeamMemberRole.Owner
            && await db.TeamMembers.AnyAsync(member => member.TeamId == team.Id && member.UserId == currentUser.UserId, ct);
        var settings = TeamSettings.Parse(team.Settings);
        var groups = new Dictionary<string, MentionGroup>(StringComparer.Ordinal);
        if (owner || settings.MembersCanMentionChannel)
        {
            groups[MessageMention.Channel] = new MentionGroup(MessageMention.Channel, channel.Id, channel.Name);
        }

        if (channel.Type == ChannelType.Standard && (owner || settings.MembersCanMentionTeam))
        {
            groups[MessageMention.Team] = new MentionGroup(MessageMention.Team, team.Id, team.Name);
        }

        // Microsoft Learn: once a tag has members it "can be used in @mentions by anyone on the team"
        // (learn.microsoft.com/en-us/microsoftteams/manage-tags, updated 2026-10-07, read 2026-11-30).
        if (await db.TeamMembers.AnyAsync(member => member.TeamId == team.Id && member.UserId == currentUser.UserId, ct))
        {
            foreach (var tag in await db.TeamTags.AsNoTracking().Where(tag => tag.TeamId == team.Id
                         && db.TeamTagMembers.Any(member => member.TagId == tag.Id)).ToListAsync(ct))
            {
                groups["tag:" + tag.Id] = new MentionGroup(MessageMention.Tag, tag.Id, tag.Name);
            }
        }

        return new MentionScope(people, groups);
    }

    public async Task<(Team Team, Channel Channel)> RequireChannelAsync(Guid teamId, Guid channelId, bool write, CancellationToken ct)
    {
        // Readers of the channel (docs/00 D20); someone outside the team learns nothing about it.
        var channel = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId, ct);
        if (channel is null)
        {
            var inTeam = await db.TeamMembers.AnyAsync(member => member.TeamId == teamId && member.UserId == currentUser.UserId, ct)
                && await db.Teams.AnyAsync(team => team.Id == teamId, ct);
            throw AppException.NotFound(inTeam ? "channel_not_found" : "team_not_found");
        }

        var team = await db.Teams.AsNoTracking().SingleAsync(item => item.Id == teamId, ct);

        if (write && team.ArchivedAt is not null)
        {
            throw AppException.BadRequest("team_archived");
        }

        // An archived channel is read only (T-738): "All channel activity is frozen once the channel is archived".
        if (write && channel.ArchivedAt is not null)
        {
            throw AppException.BadRequest("channel_archived");
        }

        return (team, channel);
    }

    public async Task<Conversation> RequirePostAsync(Guid teamId, Guid channelId, Guid postId, CancellationToken ct) =>
        await db.Conversations.AsNoTracking().FirstOrDefaultAsync(conversation => conversation.Id == postId
            && conversation.Type == ConversationType.ChannelThread && conversation.TeamId == teamId && conversation.ChannelId == channelId, ct)
        ?? throw AppException.NotFound("post_not_found");

    /// <summary>Gives the caller a member row in the post, so <see cref="IMessageStore"/> accepts their writes and keeps their
    /// read position. A row left behind when they last left the team is opened again.</summary>
    public async Task EnsureMemberAsync(Guid postId, CancellationToken ct)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(item => item.ConversationId == postId && item.UserId == currentUser.UserId, ct);
        if (member is { LeftAt: null })
        {
            return;
        }

        if (member is not null)
        {
            member.LeftAt = null;
            member.HistoryToSequence = null;
        }
        else
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = postId, UserId = currentUser.UserId, Role = ConversationMemberRole.Member, JoinedAt = clock.GetUtcNow(),
            });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception))
        {
            // The same person's other request added it first.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Binds the caller's unsent channel uploads to the post's conversation, so <see cref="IMessageStore"/> attaches
    /// them like any chat file; anything else is left for the store to refuse.</summary>
    public async Task BindFilesAsync(Guid channelId, Guid postId, IReadOnlyList<Guid>? fileIds, CancellationToken ct)
    {
        if (fileIds is not { Count: > 0 })
        {
            return;
        }

        await db.Files.Where(file => fileIds.Contains(file.Id) && file.ChannelId == channelId && file.ConversationId == channelId
                && file.UploadedBy == currentUser.UserId && file.VersionOf == null && !db.Attachments.Any(attachment => attachment.FileId == file.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(file => file.ConversationId, postId), ct);
    }

    /// <summary>A small notice to every team member that a channel changed; clients reload the channel (no message body,
    /// BUG-056).</summary>
    public async Task PublishAsync(Guid teamId, Guid channelId, Guid postId, CancellationToken ct)
    {
        // The channel's readers, by the same rule as every read (docs/00 D20).
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId, ct);
        var recipients = channel is null ? [] : await ChannelReaders.UserIds(db, channel).Distinct().ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { teamId, channelId, postId });
        var now = clock.GetUtcNow();
        // People of other organisations in a shared channel (T-073, D92) hear of it in their own organisation, as themselves, with the
        // host named, so their open view of the channel follows at once.
        var homes = await SharedChannelGuests.HomesAsync(db, recipients, ct);
        var standIns = await db.Users.AsNoTracking().Where(u => recipients.Contains(u.Id) && u.ExternalTenantId != null).Select(u => u.Id).ToListAsync(ct);
        // Those who follow the channel's new posts (T-981) hear by this alone that their followed posts may have a new reply.
        var follows = (await db.ChannelPreferences.AsNoTracking().Where(item => item.ChannelId == channelId && item.FollowNewPostsSince != null && !item.Muted)
            .Select(item => item.UserId).ToListAsync(ct)).ToHashSet();
        var followed = JsonSerializer.SerializeToElement(new { teamId, channelId, postId, followed = true });
        var across = JsonSerializer.SerializeToElement(new { hostId = currentUser.TenantId, teamId, channelId, postId });
        await events.PublishManyAsync(recipients.Where(userId => !standIns.Contains(userId)).Select(userId =>
                new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "channel.activity", follows.Contains(userId) ? followed : payload, now))
            .Concat(homes.Values.Select(home =>
                new UserEvent(Guid.CreateVersion7(), home.TenantId, home.UserId, "channel.external.activity", across, now))).ToList(), ct);
    }

    public async Task<IReadOnlyList<ChannelPostDto>> ToDtosAsync(IReadOnlyList<Conversation> posts, int replies, CancellationToken ct)
    {
        var ids = posts.Select(post => post.Id).ToArray();
        var roots = await db.Messages.AsNoTracking().Where(message => ids.Contains(message.ConversationId) && message.Sequence == 1).ToListAsync(ct);
        var counts = await db.Messages.AsNoTracking().Where(message => ids.Contains(message.ConversationId) && message.Sequence > 1
                && message.Kind == MessageKind.Text && message.DeletedAt == null)
            .GroupBy(message => message.ConversationId).Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(item => item.Key, item => item.Count, ct);
        var latest = new List<ChatMessage>();
        // The channel's list shows people's replies only (T-839; Message Center MC1217638, updated 2026-01-26: "Automatic meeting updates in
        // channel conversations will be reduced."; "reply counts will reflect actual user responses."; "Meeting details remain accessible by
        // opening the meeting thread."): the call and meeting updates stay in the opened post.
        var automatic = replies <= ChannelPostLimits.LatestReplies;
        foreach (var id in ids)
        {
            latest.AddRange((await db.Messages.AsNoTracking().Where(message => message.ConversationId == id && message.Sequence > 1
                    && (!automatic || (message.Kind != MessageKind.System && message.Kind != MessageKind.CallEvent && message.Kind != MessageKind.MeetingEvent)))
                .OrderByDescending(message => message.Sequence).Take(replies).ToListAsync(ct)).OrderBy(message => message.Sequence));
        }

        // Everyone in the team reads the whole post, so quotes are limited to the post itself.
        var following = (await PostFollowing.Ids(db, currentUser.UserId).Where(id => ids.Contains(id)).ToListAsync(ct)).ToHashSet();
        // A post that announces a meeting (T-146): its meeting, and whether its room is open now.
        var meetings = await db.Meetings.AsNoTracking().Where(m => ids.Contains(m.ConversationId)).Select(m => new { m.ConversationId, m.Id, m.Options })
            .ToDictionaryAsync(m => m.ConversationId, ct);
        var teamIds = posts.Select(post => post.TeamId).Distinct().ToArray();
        var labelled = await db.Teams.Where(team => teamIds.Contains(team.Id) && db.TeamLabels.Any(label => label.Id == team.LabelId && !label.AllowForwarding))
            .Select(team => (Guid?)team.Id).ToListAsync(ct);
        bool ForwardingOff(Conversation post) => labelled.Contains(post.TeamId) || (meetings.TryGetValue(post.Id, out var meeting)
            && Meetings.MeetingOptionsDto.Read(meeting.Options) is { AllowForwarding: false } or { PreventCopying: true });
        var live = (await db.Calls.AsNoTracking().Where(c => ids.Contains(c.ConversationId) && c.State != CallState.Ended).Select(c => c.ConversationId)
            .ToListAsync(ct)).ToHashSet();
        // Among posts with limited replies, those the caller may still reply to although they did not write them.
        var moderated = new HashSet<Guid>();
        foreach (var channelId in posts.Where(post => post.RepliesLimited).Select(post => post.ChannelId!.Value).Distinct())
        {
            if (await ModeratesAsync(await db.Channels.AsNoTracking().SingleAsync(channel => channel.Id == channelId, ct), ct))
            {
                moderated.Add(channelId);
            }
        }

        var windows = ids.ToDictionary(id => id, _ => new MessageViews.ReadWindow(0, null));
        var views = (await MessageViews.LoadAsync(db, [.. roots, .. latest], ct, windows)).ToDictionary(view => view.Id);
        return posts.Where(post => roots.Any(root => root.ConversationId == post.Id)).Select(post =>
        {
            var root = roots.Single(message => message.ConversationId == post.Id);
            return new ChannelPostDto(post.Id, post.Title, SendMessageHandler.ToDto(views[root.Id]), counts.GetValueOrDefault(post.Id),
                post.LastMessageAt ?? root.CreatedAt,
                latest.Where(message => message.ConversationId == post.Id).Select(message => SendMessageHandler.ToDto(views[message.Id])).ToList(),
                post.AnnouncementColor, following.Contains(post.Id), meetings.TryGetValue(post.Id, out var announced) ? announced.Id : null,
                live.Contains(post.Id), post.RepliedInPostId, post.CrossPostId, post.AnnouncementImageId, ForwardingOff(post), post.RepliesLimited,
                !post.RepliesLimited || (root.SenderId == currentUser.UserId && !root.ByApp) || moderated.Contains(post.ChannelId!.Value));
        }).ToList();
    }
}

public sealed class GetChannelPostsHandler(BlueChatDbContext db, ChannelPostAccess access) : IRequestHandler<GetChannelPosts, IReadOnlyList<ChannelPostDto>>
{
    public async Task<IReadOnlyList<ChannelPostDto>> Handle(GetChannelPosts request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var posts = db.Conversations.AsNoTracking().Where(conversation => conversation.Type == ConversationType.ChannelThread
            && conversation.TeamId == request.TeamId && conversation.ChannelId == request.ChannelId && conversation.NextSequence > 1);
        if (request.Before is { } before)
        {
            posts = request.BeforeId is { } beforeId
                ? posts.Where(conversation => conversation.LastMessageAt < before || (conversation.LastMessageAt == before && conversation.Id.CompareTo(beforeId) < 0))
                : posts.Where(conversation => conversation.LastMessageAt < before);
        }

        var page = await posts.OrderByDescending(conversation => conversation.LastMessageAt).ThenByDescending(conversation => conversation.Id)
            .Take(request.Limit).ToListAsync(ct);
        return await access.ToDtosAsync(page, ChannelPostLimits.LatestReplies, ct);
    }
}

public sealed class GetChannelPostHandler(ChannelPostAccess access) : IRequestHandler<GetChannelPost, ChannelPostDto>
{
    public async Task<ChannelPostDto> Handle(GetChannelPost request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var post = await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        return (await access.ToDtosAsync([post], ChannelPostLimits.MaxThreadReplies, ct)).Single();
    }
}

public sealed class CreateChannelPostHandler(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store, ChannelPostAccess access,
    Apps.OutgoingWebhookTrigger outgoing, TimeProvider clock) : IRequestHandler<CreateChannelPost, ChannelPostDto>
{
    public async Task<ChannelPostDto> Handle(CreateChannelPost request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await access.RequireMayWriteAsync(request.TeamId, channel, reply: false, ct, ChannelWriters.Of(request.ByApp, request.Via));
        var scope = await access.MentionScopeAsync(team, channel, ct);
        // A repeated request (lost answer, retry) returns the post the first one made.
        var earlier = await db.Messages.AsNoTracking().Where(message => message.SenderId == currentUser.UserId && message.ClientMessageId == request.ClientMessageId)
            .Select(message => message.ConversationId).FirstOrDefaultAsync(ct);
        if (earlier != Guid.Empty)
        {
            var existing = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(conversation => conversation.Id == earlier
                && conversation.Type == ConversationType.ChannelThread && conversation.ChannelId == request.ChannelId, ct)
                ?? throw AppException.Conflict("client_message_reused");
            return (await access.ToDtosAsync([existing], ChannelPostLimits.LatestReplies, ct)).Single();
        }

        // T-079 "Upload an image": an image the author uploaded to this channel and not sent yet, one the server shows inline.
        if (request.AnnouncementImageId is { } imageId && !await db.Files.AnyAsync(file => file.Id == imageId && file.ChannelId == request.ChannelId
                && file.ConversationId == request.ChannelId && file.UploadedBy == currentUser.UserId && file.Status == FileStatus.Ready && file.Inline
                && file.ContentType.StartsWith("image/"), ct))
        {
            throw AppException.BadRequest("announcement_image_invalid");
        }

        var post = new Conversation
        {
            Type = ConversationType.ChannelThread, Title = string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject.Trim(),
            TeamId = request.TeamId, ChannelId = request.ChannelId, AnnouncementColor = request.AnnouncementColor, RepliedInPostId = request.RepliedInPostId,
            CrossPostId = request.CrossPostId, AnnouncementImageId = request.AnnouncementImageId, RepliesLimited = request.RepliesLimited,
        };
        db.Conversations.Add(post);
        db.ConversationMembers.Add(new ConversationMember { ConversationId = post.Id, UserId = currentUser.UserId, Role = ConversationMemberRole.Owner, JoinedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        StoredMessage first;
        try
        {
            await access.BindFilesAsync(request.ChannelId, post.Id, request.AnnouncementImageId is { } image
                ? [.. request.AttachmentIds ?? [], image] : request.AttachmentIds, ct);
            first = await store.StoreAsync(new StoreMessageRequest(post.Id, request.ClientMessageId, request.Text, request.Importance, BodyHtml: request.Html,
                AttachmentIds: request.AttachmentIds, Scope: scope, Poll: request.Poll, Card: request.Card, Via: request.Via,
                DlpOverrideReason: request.DlpOverrideReason, Forward: request.Forward, ByApp: request.ByApp), ct);
        }
        catch
        {
            // A post whose first message was refused (empty, too long…) must not stay behind as an empty post.
            db.ChangeTracker.Clear();
            await db.Conversations.Where(conversation => conversation.Id == post.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(conversation => conversation.DeletedAt, clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        await access.PublishAsync(request.TeamId, request.ChannelId, post.Id, ct);
        await outgoing.QueueAsync(channel, post.Id, first.Id, first.BodyText, request.Via, ct);
        var saved = await db.Conversations.AsNoTracking().SingleAsync(conversation => conversation.Id == post.Id, ct);
        return (await access.ToDtosAsync([saved], ChannelPostLimits.LatestReplies, ct)).Single();
    }
}

/// <summary>A reply in a post's thread. "Thread and channel" (T-078) — Microsoft: in a threads layout channel "you have the
/// option to reply to a message in the thread only, or in both the thread and the main channel conversation"
/// (support.microsoft.com/en-us/teams/teams-channels/send-or-reply-to-a-channel-message-in-microsoft-teams, read 2026-12-06) —
/// also starts a channel message with the same text that leads back to the thread. Files stay in the thread.</summary>
public sealed class ReplyToChannelPostHandler(IMessageStore store, ChannelPostAccess access, Apps.OutgoingWebhookTrigger outgoing, IMediator mediator)
    : IRequestHandler<ReplyToChannelPost, MessageDto>
{
    public async Task<MessageDto> Handle(ReplyToChannelPost request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        var writer = ChannelWriters.Of(request.ByApp, request.Via);
        await access.RequireMayWriteAsync(request.TeamId, channel, reply: true, ct, writer);
        if (request.AlsoToChannel)
        {
            if (channel.Layout != ChannelLayout.Threads)
            {
                throw AppException.BadRequest("thread_and_channel_needs_threads");
            }

            // Starting a channel message is a post, not a reply: the channel's moderation decides.
            await access.RequireMayWriteAsync(request.TeamId, channel, reply: false, ct, writer);
        }

        var post = await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await access.RequireMayReplyAsync(channel, post, ct, writer, request.Via);
        await access.EnsureMemberAsync(request.PostId, ct);
        await access.BindFilesAsync(request.ChannelId, request.PostId, request.AttachmentIds, ct);
        var stored = await store.StoreAsync(new StoreMessageRequest(request.PostId, request.ClientMessageId, request.Text, MessageImportance.Normal,
            BodyHtml: request.Html, AttachmentIds: request.AttachmentIds, Scope: await access.MentionScopeAsync(team, channel, ct), Card: request.Card,
            Via: request.Via, DlpOverrideReason: request.DlpOverrideReason, ByApp: request.ByApp), ct);
        await access.PublishAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await outgoing.QueueAsync(channel, request.PostId, stored.Id, stored.BodyText, request.Via, ct);
        if (request.AlsoToChannel)
        {
            // Its own client id, derived, so a retried reply finds the channel message the first attempt made.
            var channelCopy = new Guid(System.Security.Cryptography.SHA256.HashData(
                [.. request.ClientMessageId.ToByteArray(), .. "thread-and-channel"u8]).AsSpan(0, 16));
            await mediator.Send(new CreateChannelPost(request.TeamId, request.ChannelId, channelCopy, null, stored.BodyText, string.IsNullOrEmpty(stored.BodyHtml) ? null : stored.BodyHtml,
                Via: request.Via, DlpOverrideReason: request.DlpOverrideReason, RepliedInPostId: request.PostId, ByApp: request.ByApp), ct);
        }

        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class EditChannelMessageHandler(IMessageStore store, ChannelPostAccess access, BlueChatDbContext db, BotCaller bot)
    : IRequestHandler<EditChannelMessage, MessageDto>
{
    public async Task<MessageDto> Handle(EditChannelMessage request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await access.EnsureMemberAsync(request.PostId, ct);
        await BlueChat.Application.Features.Apps.AppMessages.RequireMayChangeAsync(db, bot, request.PostId, request.MessageId, ct);
        if (!bot.IsSet)
        {
            await access.RequireTeamMessageRightAsync(team, settings => settings.MembersCanEditMessages, ct);
        }

        // Only a post is marked as important, not a reply.
        if (request.Importance is not null && !await db.Messages.AnyAsync(message => message.Id == request.MessageId && message.ConversationId == request.PostId
                && message.Sequence == 1, ct))
        {
            throw AppException.BadRequest("message_invalid");
        }

        var stored = await store.EditAsync(request.PostId, request.MessageId, request.Text, request.Importance, bodyHtml: request.Html,
            scope: await access.MentionScopeAsync(team, channel, ct), ct: ct, dlpOverrideReason: request.DlpOverrideReason);
        await access.PublishAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class SetChannelMessageDeletedHandler(IMessageStore store, ChannelPostAccess access, BlueChatDbContext db, BotCaller bot,
    IPolicyResolver policies, ICurrentUser currentUser)
    : IRequestHandler<SetChannelMessageDeleted, MessageDto>
{
    public async Task<MessageDto> Handle(SetChannelMessageDeleted request, CancellationToken ct)
    {
        var (team, _) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await access.EnsureMemberAsync(request.PostId, ct);
        await BlueChat.Application.Features.Apps.AppMessages.RequireMayChangeAsync(db, bot, request.PostId, request.MessageId, ct,
            mayDeleteAppMessage: !bot.IsSet && request.Deleted && (await policies.MessagingAsync(currentUser.UserId, ct)).UsersCanDeleteBotMessages);
        if (!bot.IsSet)
        {
            await access.RequireTeamMessageRightAsync(team, settings => settings.MembersCanDeleteMessages, ct);
        }

        // "Owners can delete sent messages … excluding their own" (T-630): a team owner, as the messaging policy allows.
        var byTeamOwner = !bot.IsSet && request.Deleted
            && await db.Messages.AnyAsync(m => m.Id == request.MessageId && m.ConversationId == request.PostId && m.SenderId != currentUser.UserId, ct)
            && await access.RoleInTeamAsync(team.Id, ct) == TeamMemberRole.Owner
            && (await policies.MessagingAsync(currentUser.UserId, ct)).AllowOwnerDeleteMessage;
        var stored = await store.SetDeletedAsync(request.PostId, request.MessageId, request.Deleted, byTeamOwner, ct);
        await access.PublishAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class ReactToChannelMessageHandler(IMessageStore store, ChannelPostAccess access, BlueChatDbContext db, IPolicyResolver policies,
    ICurrentUser currentUser, Apps.WorkflowReactions workflows) : IRequestHandler<ReactToChannelMessage, MessageDto>
{
    public async Task<MessageDto> Handle(ReactToChannelMessage request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await Reactions.RequireUsableAsync(db, policies, currentUser, request.Emoji, request.Present, ct);
        await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        await access.EnsureMemberAsync(request.PostId, ct);
        var stored = await store.SetReactionAsync(request.PostId, request.MessageId, request.Emoji, request.Present, ct);
        await access.PublishAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        if (request.Present)
        {
            await workflows.ReactedAsync(request.PostId, request.ChannelId, request.MessageId, request.Emoji, ct);
        }

        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class GetChannelFilesValidator : AbstractValidator<GetChannelFiles>
{
    public GetChannelFilesValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Limit).InclusiveBetween(1, 200);
    }
}

public sealed class GetChannelFilesHandler(BlueChatDbContext db, ChannelPostAccess access)
    : IRequestHandler<GetChannelFiles, IReadOnlyList<BlueChat.Application.Features.Files.SharedFileDto>>
{
    public async Task<IReadOnlyList<BlueChat.Application.Features.Files.SharedFileDto>> Handle(GetChannelFiles request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        if (request.FolderId is { } folderId && !await db.ChannelFolders.AnyAsync(folder => folder.Id == folderId && folder.ChannelId == request.ChannelId, ct))
        {
            throw AppException.NotFound("folder_not_found");
        }

        var library = await db.Files.AsNoTracking()
            .Where(file => file.ChannelId == request.ChannelId && file.LibraryAt != null && file.Status == FileStatus.Ready && file.FolderId == request.FolderId)
            .OrderByDescending(file => file.LibraryAt).Take(request.Limit)
            .Select(file => new BlueChat.Application.Features.Files.SharedFileDto(file.Id, file.Name, file.Size, file.ContentType, file.Inline, null, null,
                file.UploadedBy, file.LibraryAt!.Value))
            .ToListAsync(ct);
        if (request.FolderId is not null)
        {
            return library;
        }

        var posted = await (
            from attachment in db.Attachments
            join message in db.Messages on attachment.MessageId equals message.Id
            join conversation in db.Conversations on message.ConversationId equals conversation.Id
            join file in db.Files on attachment.FileId equals file.Id
            where conversation.ChannelId == request.ChannelId && conversation.Type == ConversationType.ChannelThread
                && message.DeletedAt == null && file.Status == FileStatus.Ready
            orderby message.CreatedAt descending, attachment.SortOrder
            select new BlueChat.Application.Features.Files.SharedFileDto(file.Id, file.Name, file.Size, file.ContentType, file.Inline, message.Id,
                message.Sequence, message.SenderId, message.CreatedAt))
            .Take(request.Limit).ToListAsync(ct);
        return posted.Concat(library).OrderByDescending(file => file.SentAt).Take(request.Limit).ToList();
    }
}

/// <summary>Puts a file the caller uploaded for this channel straight into its Files tab, without a post (T-083). Microsoft Support
/// (add-content-and-notes-to-a-team-in-microsoft-teams, read 2026-12-06): "upload files or folders directly to the Files tab". Who may
/// upload is who may post in the channel's team (not archived).</summary>
public sealed record AddChannelLibraryFile(Guid TeamId, Guid ChannelId, Guid FileId, Guid? FolderId = null, string? DlpOverrideReason = null)
    : IRequest<BlueChat.Application.Features.Files.SharedFileDto>;

public sealed class AddChannelLibraryFileValidator : AbstractValidator<AddChannelLibraryFile>
{
    public AddChannelLibraryFileValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.FileId).NotEmpty();
    }
}

public sealed class AddChannelLibraryFileHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TimeProvider clock,
    BlueChat.Infrastructure.Compliance.DlpGate dlp)
    : IRequestHandler<AddChannelLibraryFile, BlueChat.Application.Features.Files.SharedFileDto>
{
    public async Task<BlueChat.Application.Features.Files.SharedFileDto> Handle(AddChannelLibraryFile request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        // Only the uploader's own finished upload for this channel that is not in a post yet (sending binds it to the post).
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.ChannelId == request.ChannelId
            && item.ConversationId == request.ChannelId && item.UploadedBy == currentUser.UserId && item.VersionOf == null, ct);
        if (file is null || file.Status != FileStatus.Ready || await db.Attachments.AnyAsync(attachment => attachment.FileId == file.Id, ct))
        {
            throw AppException.BadRequest("attachments_invalid");
        }

        if (request.FolderId is { } folderId && !await db.ChannelFolders.AnyAsync(folder => folder.Id == folderId && folder.ChannelId == request.ChannelId, ct))
        {
            throw AppException.NotFound("folder_not_found");
        }

        if (file.LibraryAt is null)
        {
            await dlp.RequireFileAsync(file, file.Name, channel: true, request.ChannelId, request.DlpOverrideReason, ct);
        }

        file.LibraryAt ??= clock.GetUtcNow();
        file.FolderId = request.FolderId;
        await db.SaveChangesAsync(ct);
        return new BlueChat.Application.Features.Files.SharedFileDto(file.Id, file.Name, file.Size, file.ContentType, file.Inline, null, null,
            file.UploadedBy, file.LibraryAt.Value);
    }
}

/// <summary>What the composer offers after "@" in a channel: its readers and the group mentions the caller may use.</summary>
public sealed record ChannelMentionsDto(IReadOnlyList<ChannelMentionPerson> People, IReadOnlyList<ChannelMentionGroup> Groups);

public sealed record ChannelMentionPerson(Guid UserId, string? DisplayName);

/// <summary><c>Key</c> is the <c>data-id</c> the client sends: <c>team</c>, <c>channel</c> or <c>tag:&lt;id&gt;</c>.</summary>
public sealed record ChannelMentionGroup(string Key, string Kind, string Label);

public sealed record GetChannelMentions(Guid TeamId, Guid ChannelId) : IRequest<ChannelMentionsDto>;

public sealed class GetChannelMentionsValidator : AbstractValidator<GetChannelMentions>
{
    public GetChannelMentionsValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class GetChannelMentionsHandler(ChannelPostAccess access) : IRequestHandler<GetChannelMentions, ChannelMentionsDto>
{
    public async Task<ChannelMentionsDto> Handle(GetChannelMentions request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var scope = await access.MentionScopeAsync(team, channel, ct);
        return new ChannelMentionsDto(
            scope.People.OrderBy(person => person.Value, StringComparer.CurrentCultureIgnoreCase).Select(person => new ChannelMentionPerson(person.Key, person.Value)).ToList(),
            scope.Groups.OrderBy(group => group.Value.Kind == MessageMention.Tag).ThenBy(group => group.Value.Label, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new ChannelMentionGroup(group.Key, group.Value.Kind, group.Value.Label)).ToList());
    }
}
