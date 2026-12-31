using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Activity;

/// <summary>Writes the activity feed (spec 8.4, docs/00 D24). Items are added to the caller's unit of work, so they commit
/// with what caused them; <see cref="PublishAsync"/> then tells each recipient, after the commit. Microsoft Support "Explore
/// the Activity feed in Microsoft Teams" (read 2026-11-30): "@mentions of you", "@team mentions", "@channel mentions",
/// "replies to your posts", "You were added to a team", "You were made a team owner"; items "remain in your feed for 30 days".</summary>
public sealed class ActivityFeed(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock, Push.PushOutbox push,
    IEnumerable<Chat.ISenderMask> senderMasks)
{
    /// <summary>In a meeting chat hiding attendee names (T-508): the id each person told of the caller's message sees them as.</summary>
    private (Guid Conversation, Func<Guid, Guid> SeenAs)? _mask;

    private async Task MaskAsync(Guid conversationId, CancellationToken ct)
    {
        _mask = null;
        foreach (var mask in senderMasks)
        {
            if (await mask.ForAsync(conversationId, currentUser.UserId, ct) is { } seenAs)
            {
                _mask = (conversationId, seenAs);
                return;
            }
        }
    }

    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <summary>The most specific reason wins when one person is reached several ways by one message.</summary>
    private static readonly ActivityKind[] MentionPriority =
        [ActivityKind.Mention, ActivityKind.TagMention, ActivityKind.ChannelMention, ActivityKind.TeamMention, ActivityKind.EveryoneMention];

    private readonly List<ActivityItem> pending = [];

    /// <summary>Entries of channels set to "Activity" only: no push, and no pop-up in the app either.</summary>
    private readonly HashSet<Guid> quiet = [];

    /// <summary>Mentions in a new or edited message. <paramref name="before"/>: the mentions the message had already (an edit
    /// notifies only who it newly mentions).</summary>
    public async Task MentionsAsync(ChatMessage message, IReadOnlyList<MessageMention> mentions, IReadOnlyList<MessageMention>? before,
        CancellationToken ct)
    {
        var added = mentions.Where(mention => before is null || !before.Contains(mention)).ToList();
        if (added.Count == 0)
        {
            return;
        }

        await MaskAsync(message.ConversationId, ct);
        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == message.ConversationId, ct);
        var reasons = new Dictionary<Guid, ActivityKind>();
        void Reach(IEnumerable<Guid> users, ActivityKind kind)
        {
            foreach (var user in users)
            {
                if (!reasons.TryGetValue(user, out var current) || Array.IndexOf(MentionPriority, kind) < Array.IndexOf(MentionPriority, current))
                {
                    reasons[user] = kind;
                }
            }
        }

        var channel = conversation.ChannelId is { } channelId ? await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId, ct) : null;
        var readers = channel is null
            ? db.ConversationMembers.Where(member => member.ConversationId == conversation.Id && member.LeftAt == null).Select(member => member.UserId)
            : ChannelReaders.UserIds(db, channel);
        foreach (var mention in added)
        {
            switch (mention.Kind)
            {
                case MessageMention.User when mention.UserId is { } user:
                    Reach(await readers.Where(id => id == user).ToListAsync(ct), ActivityKind.Mention);
                    break;
                case MessageMention.Everyone:
                    Reach(await readers.ToListAsync(ct), ActivityKind.EveryoneMention);
                    break;
                case MessageMention.Team when conversation.TeamId is { } team:
                    Reach(await db.TeamMembers.Where(member => member.TeamId == team).Select(member => member.UserId).ToListAsync(ct), ActivityKind.TeamMention);
                    break;
                case MessageMention.Channel:
                    Reach(await readers.ToListAsync(ct), ActivityKind.ChannelMention);
                    break;
                case MessageMention.Tag when mention.TargetId is { } tag:
                    Reach(await db.TeamTagMembers.Where(member => member.TagId == tag && readers.Contains(member.UserId)).Select(member => member.UserId)
                        .ToListAsync(ct), ActivityKind.TagMention);
                    break;
            }
        }

        // T-524: a muted channel reaches the person only by their name; a channel's tag mentions can be turned off on their own.
        var quiet = conversation.ChannelId is { } quietIn
            ? (await db.ChannelPreferences.AsNoTracking().Where(item => item.ChannelId == quietIn && reasons.Keys.Contains(item.UserId)
                    && (item.Muted || !item.NotifyTagMentions)).Select(item => new { item.UserId, item.Muted }).ToListAsync(ct))
                .ToDictionary(item => item.UserId, item => item.Muted)
            : [];
        foreach (var (user, kind) in reasons.Where(reason => reason.Key != currentUser.UserId
            && !(quiet.TryGetValue(reason.Key, out var muted) && reason.Value != ActivityKind.Mention && (muted || reason.Value == ActivityKind.TagMention))))
        {
            var choice = await ChatChoiceAsync(user, kind switch
            {
                ActivityKind.Mention => "mentions",
                ActivityKind.TagMention => "tags",
                _ => "teamMentions",
            }, ct);
            if (choice == "off")
            {
                continue;
            }

            Add(new ActivityItem { UserId = user, Kind = kind, ActorId = currentUser.UserId, ConversationId = conversation.Id, MessageId = message.Id,
                TeamId = conversation.TeamId, ChannelId = conversation.ChannelId }, choice != "feed" && await BannerAsync(user, conversation.ChannelId, kind, ct));
            // Someone mentioned in a post follows it from then on.
            if (conversation.ChannelId is { } mentionedIn && kind == ActivityKind.Mention)
            {
                await FollowAsync(conversation.Id, mentionedIn, user, ct);
            }
        }
    }

    /// <summary>
    /// Mentions in the notes of a meeting (T-982) or, without one, of a group chat (T-1023): each person hears once of a mention that was not there before, not again with every save, as
    /// their choice for mentions has it. The entry names the meeting and opens its notes; the line naming them is its preview.
    /// </summary>
    public async Task NoteMentionsAsync(Guid? meetingId, Guid conversationId, string? title, string before, string after, CancellationToken ct)
    {
        var had = MessageContent.NoteMentions(before);
        var added = MessageContent.NoteMentions(after)
            .Where(mention => mention.Key != currentUser.UserId && mention.Value.Count > (had.TryGetValue(mention.Key, out var lines) ? lines.Count : 0)).ToList();
        if (added.Count == 0)
        {
            return;
        }

        await MaskAsync(conversationId, ct);
        foreach (var (user, lines) in added)
        {
            var choice = await ChatChoiceAsync(user, "mentions", ct);
            if (choice == "off")
            {
                continue;
            }

            var known = had.TryGetValue(user, out var old) ? old : [];
            Add(new ActivityItem { UserId = user, Kind = ActivityKind.Mention, ActorId = currentUser.UserId, ConversationId = conversationId, MeetingId = meetingId,
                Detail = title is null ? null : Short(title), Preview = Clip(lines.FirstOrDefault(line => !known.Contains(line)) ?? lines[^1]) }, choice != "feed");
        }
    }

    /// <summary>Where a kind of chat and channel notification shows for a person (T-576; Microsoft Support "Manage notifications in
    /// Microsoft Teams", read 2026-12-15: "Next to each notification type, select the dropdown menu to choose where you want the
    /// notifications to appear or select Off"): "both" (the default), "feed" or "off".</summary>
    private async Task<string> ChatChoiceAsync(Guid userId, string kind, CancellationToken ct)
    {
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        if (json is null)
        {
            return "both";
        }

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("chatNotifications", out var map) && map.ValueKind == System.Text.Json.JsonValueKind.Object
            && map.TryGetProperty(kind, out var value) && value.GetString() is "feed" or "off" ? value.GetString()! : "both";
    }

    private Task<bool> MutedAsync(Guid userId, Guid? channelId, CancellationToken ct) =>
        channelId is null ? Task.FromResult(false) : db.ChannelPreferences.AnyAsync(item => item.UserId == userId && item.ChannelId == channelId && item.Muted, ct);

    /// <summary>T-082: the channel's own notifications ("Activity" only) do not pop up; personal ones always may.</summary>
    private async Task<bool> BannerAsync(Guid userId, Guid? channelId, ActivityKind kind, CancellationToken ct) =>
        channelId is null || kind is ActivityKind.Mention or ActivityKind.Reply
        || await db.ChannelPreferences.Where(item => item.UserId == userId && item.ChannelId == channelId)
            .Select(item => (bool?)item.NotifyBanner).FirstOrDefaultAsync(ct) != false;

    /// <summary>Starts following a post unless the person already does or chose to stop. One statement that leaves an
    /// existing row alone, so a "Follow" pressed at the same moment never makes the message itself fail.</summary>
    public Task FollowAsync(Guid postId, Guid channelId, Guid userId, CancellationToken ct) => PostFollows.UpsertAsync(db, currentUser.TenantId,
        postId, channelId, userId, following: true, overwrite: false, clock.GetUtcNow(), currentUser.UserId, ct);


    /// <summary>A new channel post: its author follows it; people who get all new posts of the channel hear of it.</summary>
    public async Task NewPostAsync(ChatMessage post, CancellationToken ct)
    {
        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == post.ConversationId, ct);
        if (conversation.Type != ConversationType.ChannelThread || post.Sequence != 1 || conversation.ChannelId is not { } channelId)
        {
            return;
        }

        await FollowAsync(conversation.Id, channelId, currentUser.UserId, ct);
        var channel = await db.Channels.AsNoTracking().SingleAsync(item => item.Id == channelId, ct);
        var readers = ChannelReaders.UserIds(db, channel);
        var subscribers = await db.ChannelPreferences.Where(item => item.ChannelId == channelId && item.NotifyNewPosts && readers.Contains(item.UserId))
            .Select(item => new { item.UserId, item.NotifyBanner }).ToListAsync(ct);
        foreach (var subscriber in subscribers.Where(item => item.UserId != currentUser.UserId && !pending.Any(p => p.UserId == item.UserId && p.MessageId == post.Id)))
        {
            Add(new ActivityItem { UserId = subscriber.UserId, Kind = ActivityKind.NewPost, ActorId = currentUser.UserId, ConversationId = conversation.Id,
                MessageId = post.Id, TeamId = conversation.TeamId, ChannelId = channelId }, subscriber.NotifyBanner);
        }
    }

    /// <summary>
    /// "Meet now" started in a channel (T-706): everyone who reads the channel hears of it, unless they turned "Meet now start
    /// notifications" off; the entry opens the meeting's post.
    /// </summary>
    public async Task MeetNowStartedAsync(Guid postId, Guid teamId, Guid channelId, string title, CancellationToken ct)
    {
        var channel = await db.Channels.AsNoTracking().SingleAsync(item => item.Id == channelId, ct);
        var readers = await ChannelReaders.UserIds(db, channel).Where(id => id != currentUser.UserId).ToListAsync(ct);
        var settings = await db.UserSettings.AsNoTracking().Where(s => readers.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
        var off = new HashSet<Guid>();
        foreach (var row in settings)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(row.Settings);
            if (doc.RootElement.TryGetProperty("meetNowStartNotifications", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.False)
            {
                off.Add(row.UserId);
            }
        }

        foreach (var userId in readers.Where(id => !off.Contains(id)))
        {
            Add(new ActivityItem { UserId = userId, Kind = ActivityKind.MeetingStarted, ActorId = currentUser.UserId, ConversationId = postId,
                TeamId = teamId, ChannelId = channelId, Detail = Short(title) });
        }
    }

    /// <summary>A reply in a channel post: its author hears of it ("replies to your posts"), unless they wrote it.</summary>
    public async Task ReplyAsync(ChatMessage reply, CancellationToken ct)
    {
        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == reply.ConversationId, ct);
        if (conversation.Type != ConversationType.ChannelThread || reply.Sequence <= 1)
        {
            return;
        }

        var author = await db.Messages.AsNoTracking().Where(message => message.ConversationId == conversation.Id && message.Sequence == 1)
            .Select(message => (Guid?)message.SenderId).FirstOrDefaultAsync(ct);
        if (author is { } user && user != currentUser.UserId && !pending.Any(item => item.UserId == user && item.MessageId == reply.Id)
            && !await MutedAsync(user, conversation.ChannelId, ct)
            && !await db.PostFollows.AnyAsync(item => item.PostId == conversation.Id && item.UserId == user && !item.Following, ct)
            && await ReadsAsync(user, conversation, reply, ct) && await ChatChoiceAsync(user, "replies", ct) is var replies && replies != "off")
        {
            Add(new ActivityItem { UserId = user, Kind = ActivityKind.Reply, ActorId = currentUser.UserId, ConversationId = conversation.Id,
                MessageId = reply.Id, TeamId = conversation.TeamId, ChannelId = conversation.ChannelId }, replies != "feed");
        }

        if (conversation.ChannelId is not { } channelId)
        {
            return;
        }

        // Followers of the post, and people who get every reply of the channel, who still read it.
        var channel = await db.Channels.AsNoTracking().SingleAsync(item => item.Id == channelId, ct);
        var readers = ChannelReaders.UserIds(db, channel);
        var unfollowed = db.PostFollows.Where(item => item.PostId == conversation.Id && !item.Following).Select(item => item.UserId)
            .Union(db.ChannelPreferences.Where(item => item.ChannelId == channelId && item.Muted).Select(item => item.UserId));
        var followers = await db.PostFollows.Where(item => item.PostId == conversation.Id && item.Following && readers.Contains(item.UserId)
                && !unfollowed.Contains(item.UserId))
            .Select(item => item.UserId)
            .Union(db.ChannelPreferences.Where(item => item.ChannelId == channelId && item.IncludeThreadReplies && readers.Contains(item.UserId)
                && !unfollowed.Contains(item.UserId)).Select(item => item.UserId))
            .ToListAsync(ct);
        foreach (var follower in followers.Where(id => id != currentUser.UserId && !pending.Any(item => item.UserId == id && item.MessageId == reply.Id)))
        {
            // T-577 (Microsoft Support "Manage channel notifications in Microsoft Teams", read 2026-12-15): "replies to followed threads and
            // posts" on or off, in the "Activity feed and banner" or only the "Activity feed".
            var choice = await ChatChoiceAsync(follower, "followed", ct);
            if (choice == "off")
            {
                continue;
            }

            Add(new ActivityItem { UserId = follower, Kind = ActivityKind.ThreadReply, ActorId = currentUser.UserId, ConversationId = conversation.Id,
                MessageId = reply.Id, TeamId = conversation.TeamId, ChannelId = channelId },
                choice != "feed" && await BannerAsync(follower, channelId, ActivityKind.ThreadReply, ct));
        }

        // Replying is following.
        await FollowAsync(conversation.Id, channelId, currentUser.UserId, ct);
    }

    /// <summary>A reaction to someone's message; once per person, message and emoji.</summary>
    public async Task ReactionAsync(ChatMessage message, string emoji, CancellationToken ct)
    {
        if (message.SenderId == currentUser.UserId || await db.ActivityItems.AnyAsync(item => item.UserId == message.SenderId
                && item.Kind == ActivityKind.Reaction && item.MessageId == message.Id && item.ActorId == currentUser.UserId && item.Detail == emoji, ct))
        {
            return;
        }

        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == message.ConversationId, ct);
        var choice = await ChatChoiceAsync(message.SenderId, "reactions", ct);
        if (choice == "off" || !await ReadsAsync(message.SenderId, conversation, message, ct))
        {
            return;
        }

        await MaskAsync(message.ConversationId, ct);
        Add(new ActivityItem { UserId = message.SenderId, Kind = ActivityKind.Reaction, ActorId = currentUser.UserId, ConversationId = conversation.Id,
            MessageId = message.Id, TeamId = conversation.TeamId, ChannelId = conversation.ChannelId, Detail = emoji }, choice != "feed");
    }

    /// <summary>Whether <paramref name="userId"/> still reads <paramref name="message"/>: nobody hears (by feed, push or email)
    /// of a place they left.</summary>
    private async Task<bool> ReadsAsync(Guid userId, Conversation conversation, ChatMessage message, CancellationToken ct)
    {
        if (conversation.ChannelId is { } channelId)
        {
            var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId, ct);
            return channel is not null && await ChannelReaders.UserIds(db, channel).AnyAsync(id => id == userId, ct);
        }

        return await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversation.Id && member.UserId == userId && member.LeftAt == null
            && member.HistoryFromSequence <= message.Sequence, ct);
    }

    /// <summary>A call rang for <paramref name="userId"/> and nobody answered it (T-133); the actor is the caller.</summary>
    /// <summary>Someone made <paramref name="userId"/> one of their delegates (T-530).</summary>
    public void AddedAsDelegate(Guid userId)
    {
        if (userId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = userId, Kind = ActivityKind.AddedAsDelegate, ActorId = currentUser.UserId });
        }
    }

    public void MissedCall(Guid userId, Guid callerId, Guid conversationId)
    {
        if (userId != callerId)
        {
            Add(new ActivityItem { UserId = userId, Kind = ActivityKind.MissedCall, ActorId = callerId, ConversationId = conversationId });
        }
    }

    /// <summary>Invited to a meeting (T-090): the actor is the organiser (or the invitee who forwarded it, with their note, T-458), the
    /// entry opens the meeting's chat.</summary>
    public void MeetingInvite(Guid userId, Guid conversationId, string title, string? note = null)
    {
        if (userId != currentUser.UserId)
        {
            AddCalendar(new ActivityItem { UserId = userId, Kind = ActivityKind.MeetingInvite, ActorId = currentUser.UserId, ConversationId = conversationId,
                Detail = Short(title), Preview = Clip(note) }, "invites"); // the detail column holds 64 (BUG-086)
        }
    }

    /// <summary>An invitee forwarded the organiser's meeting to others (T-458): the organiser is told, the actor is who forwarded it.</summary>
    public void MeetingForwarded(Guid organizerId, Guid conversationId, string title, string forwardedTo)
    {
        if (organizerId != currentUser.UserId)
        {
            AddCalendar(new ActivityItem { UserId = organizerId, Kind = ActivityKind.MeetingForwarded, ActorId = currentUser.UserId, ConversationId = conversationId,
                Detail = Short(title), Preview = Clip(forwardedTo) }, "forwarded");
        }
    }

    /// <summary>Someone shared a meeting's recap with this person (T-881).</summary>
    public void RecapShared(Guid userId, Guid meetingId, string title)
    {
        if (userId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = userId, Kind = ActivityKind.RecapShared, ActorId = currentUser.UserId, MeetingId = meetingId, Detail = Short(title) });
        }
    }

    /// <summary>Someone shared a recording with this person (T-883).</summary>
    public void RecordingShared(Guid userId, Guid recordingId, string? title)
    {
        if (userId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = userId, Kind = ActivityKind.RecordingShared, ActorId = currentUser.UserId, RecordingId = recordingId,
                Detail = title is null ? null : Short(title) });
        }
    }

    /// <summary>Someone asked an organiser for a meeting's recap (T-882).</summary>
    public void RecapAccessRequested(Guid organizerId, Guid meetingId, string title)
    {
        if (organizerId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = organizerId, Kind = ActivityKind.RecapAccessRequested, ActorId = currentUser.UserId, MeetingId = meetingId, Detail = Short(title) });
        }
    }

    /// <summary>The answer in the detail of an entry about a proposed time (T-1007), beside the <see cref="MeetingResponse"/> values.</summary>
    public const int ProposedAnswer = 5;

    /// <summary>An invitee answered the organiser's meeting (T-549; "the organizer will be notified of your response"), with their note.</summary>
    public void MeetingResponded(Guid organizerId, Guid conversationId, string title, int response, string? note)
    {
        if (organizerId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = organizerId, Kind = ActivityKind.MeetingResponse, ActorId = currentUser.UserId, ConversationId = conversationId,
                Detail = $"{response}|{(title.Length > 61 ? title[..60] + "…" : title)}", Preview = Clip(note) });
        }
    }

    /// <summary>Someone invited by e-mail asks for another time (T-1010): they have no account to be the actor, so the entry says their address.</summary>
    public void GuestProposed(Guid tenantId, Guid organizerId, Guid conversationId, string title, string email) =>
        Add(new ActivityItem { TenantId = tenantId, UserId = organizerId, Kind = ActivityKind.MeetingResponse, ConversationId = conversationId,
            Detail = $"{ProposedAnswer}|{(title.Length > 61 ? title[..60] + "…" : title)}", Preview = Clip(email) });

    private readonly Dictionary<(Guid User, string Kind), string> _calendar = [];

    /// <summary>Calendar notifications as each person chose (T-567): "both", "feed" or "off"; loaded before the meeting entries are added.</summary>
    public async Task PrepareCalendarAsync(IEnumerable<Guid> userIds, string kind, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        var rows = await db.UserSettings.AsNoTracking().Where(s => ids.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
        foreach (var row in rows)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(row.Settings);
            if (doc.RootElement.TryGetProperty("calendarNotifications", out var map) && map.ValueKind == System.Text.Json.JsonValueKind.Object
                && map.TryGetProperty(kind, out var value) && value.GetString() is "feed" or "off")
            {
                _calendar[(row.UserId, kind)] = value.GetString()!;
            }
        }
    }

    private void AddCalendar(ActivityItem item, string kind)
    {
        switch (_calendar.GetValueOrDefault((item.UserId, kind), "both"))
        {
            case "off":
                return;
            case "feed":
                Add(item, banner: false);
                return;
            default:
                Add(item);
                return;
        }
    }

    /// <summary>The organiser changed a meeting I am invited to (T-567).</summary>
    public void MeetingUpdated(Guid userId, Guid conversationId, string title)
    {
        if (userId != currentUser.UserId)
        {
            AddCalendar(new ActivityItem { UserId = userId, Kind = ActivityKind.MeetingUpdated, ActorId = currentUser.UserId, ConversationId = conversationId,
                Detail = Short(title) }, "updates");
        }
    }

    /// <summary>The organiser cancelled a meeting I am invited to (T-567).</summary>
    public void MeetingCancelled(Guid userId, Guid conversationId, string title)
    {
        if (userId != currentUser.UserId)
        {
            AddCalendar(new ActivityItem { UserId = userId, Kind = ActivityKind.MeetingCancelled, ActorId = currentUser.UserId, ConversationId = conversationId,
                Detail = Short(title) }, "cancellations");
        }
    }

    /// <summary>Nobody checked in to my meeting's room, so others can book it (T-1049).</summary>
    public void RoomReleased(Guid userId, Guid conversationId, string roomAndTitle) =>
        AddCalendar(new ActivityItem { UserId = userId, Kind = ActivityKind.RoomReleased, ActorId = userId, ConversationId = conversationId, Detail = Short(roomAndTitle) }, "updates");

    private static string Short(string title) => title.Length > 64 ? title[..63] + "…" : title;

    private static string? Clip(string? text) => text is { Length: > 150 } ? text[..149] + "…" : text; // the preview column holds 150

    /// <summary>An app's notification (T-090): the actor is the bot's user; the entry opens the chat or channel post it is about.</summary>
    public void AppNotification(Guid userId, Guid botUserId, Guid conversationId, Guid? teamId, Guid? channelId, string reason, string? preview,
        long? chainId = null, bool banner = true) =>
        Add(new ActivityItem
        {
            UserId = userId, Kind = ActivityKind.AppNotification, ActorId = botUserId, ConversationId = conversationId, TeamId = teamId, ChannelId = channelId,
            Detail = reason, Preview = preview, ChainId = chainId,
        }, banner);

    /// <summary>A reminder the person set on a message came due (T-046): only in the feed here; a banner, if wanted, goes on its own.</summary>
    public void Reminder(Guid userId, Guid conversationId, Guid messageId, Guid? teamId, Guid? channelId, string? preview) =>
        Add(new ActivityItem
        {
            UserId = userId, Kind = ActivityKind.Reminder, ActorId = userId, ConversationId = conversationId, MessageId = messageId, TeamId = teamId,
            ChannelId = channelId, Preview = preview,
        }, banner: false);

    /// <summary>An owner's team expires in <paramref name="days"/> days (T-741); told as if by themselves.</summary>
    public void TeamExpiring(Guid userId, Guid teamId, int days) =>
        Add(new ActivityItem { UserId = userId, Kind = ActivityKind.TeamExpiring, ActorId = userId, TeamId = teamId, Detail = days.ToString(System.Globalization.CultureInfo.InvariantCulture) });

    /// <summary>Someone was added to a team, or made one of its owners.</summary>
    public void Team(Guid userId, Guid teamId, ActivityKind kind)
    {
        if (userId != currentUser.UserId)
        {
            Add(new ActivityItem { UserId = userId, Kind = kind, ActorId = currentUser.UserId, TeamId = teamId });
        }
    }

    private void Add(ActivityItem item, bool banner = true)
    {
        // Set already when nobody is signed in (someone invited by e-mail).
        item.TenantId = item.TenantId == Guid.Empty ? currentUser.TenantId : item.TenantId;
        // A hidden attendee reaches another attendee as their stand-in, whose name nobody can look up (T-508).
        if (_mask is { } mask && item.ConversationId == mask.Conversation && item.ActorId == currentUser.UserId)
        {
            item.ActorId = mask.SeenAs(item.UserId);
        }

        db.ActivityItems.Add(item);
        pending.Add(item);
        if (banner)
        {
            push.Enqueue(item.TenantId, item.UserId, PushKind.Activity, item.ActorId, item.Id, item.MessageId);
        }
        else
        {
            quiet.Add(item.Id);
        }
    }

    /// <summary>People this unit of work already tells about <paramref name="messageId"/> through their feed.</summary>
    public IReadOnlySet<Guid> Reached(Guid messageId) => pending.Where(item => item.MessageId == messageId).Select(item => item.UserId).ToHashSet();

    /// <summary>Forgets what was added when the unit of work is thrown away (a retried or failed save).</summary>
    public void Discard()
    {
        pending.Clear();
        quiet.Clear();
    }

    /// <summary>After the commit: each recipient's open sessions learn that their feed has something new.</summary>
    public async Task PublishAsync(CancellationToken ct)
    {
        if (pending.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var batch = pending.Select(item => new UserEvent(Guid.CreateVersion7(), item.TenantId, item.UserId, "activity.new",
            JsonSerializer.SerializeToElement(new { id = item.Id, kind = item.Kind, banner = !quiet.Contains(item.Id) }), now)).ToList();
        // People of another organisation in a shared channel (T-073, D92) hear of their entries in their own organisation, with the host named.
        var homes = await SharedChannelGuests.HomesAsync(db, pending.Select(item => item.UserId).Distinct().ToList(), ct);
        batch.AddRange(pending.Where(item => homes.ContainsKey(item.UserId)).Select(item => new UserEvent(Guid.CreateVersion7(),
            homes[item.UserId].TenantId, homes[item.UserId].UserId, "activity.external", JsonSerializer.SerializeToElement(new
            {
                hostId = item.TenantId, id = item.Id, kind = item.Kind, teamId = item.TeamId, channelId = item.ChannelId,
                banner = !quiet.Contains(item.Id),
            }), now)));
        pending.Clear();
        quiet.Clear();
        await events.PublishManyAsync(batch, ct);
    }
}

/// <summary>Keeps how far a person marked a post read (T-981), in one statement so two windows never collide.</summary>
public static class PostReadMarks
{
    public static Task SetAsync(BlueChatDbContext db, Guid tenantId, Guid postId, Guid channelId, Guid userId, long readSequence, DateTimeOffset now,
        CancellationToken ct) => db.Database.ExecuteSqlAsync($"""
            INSERT INTO team.post_read_marks (id, tenant_id, post_id, channel_id, user_id, read_sequence, marked_at, created_at, created_by, updated_at, updated_by)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {postId}, {channelId}, {userId}, {readSequence}, {now}, {now}, {userId}, {now}, {userId})
            ON CONFLICT (tenant_id, post_id, user_id) WHERE deleted_at IS NULL
            DO UPDATE SET read_sequence = EXCLUDED.read_sequence, marked_at = EXCLUDED.marked_at, updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by
            """, ct);
}

/// <summary>Writes a post follow without racing: INSERT … ON CONFLICT on the unique (tenant, post, user) of live rows.</summary>
public static class PostFollows
{
    public static Task UpsertAsync(BlueChatDbContext db, Guid tenantId, Guid postId, Guid channelId, Guid userId, bool following, bool overwrite,
        DateTimeOffset now, Guid actor, CancellationToken ct) => overwrite
        ? db.Database.ExecuteSqlAsync($"""
            INSERT INTO team.post_follows (id, tenant_id, post_id, channel_id, user_id, following, created_at, created_by, updated_at, updated_by)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {postId}, {channelId}, {userId}, {following}, {now}, {actor}, {now}, {actor})
            ON CONFLICT (tenant_id, post_id, user_id) WHERE deleted_at IS NULL
            DO UPDATE SET following = EXCLUDED.following, updated_at = EXCLUDED.updated_at, updated_by = EXCLUDED.updated_by
            """, ct)
        : db.Database.ExecuteSqlAsync($"""
            INSERT INTO team.post_follows (id, tenant_id, post_id, channel_id, user_id, following, created_at, created_by, updated_at, updated_by)
            VALUES ({Guid.CreateVersion7()}, {tenantId}, {postId}, {channelId}, {userId}, {following}, {now}, {actor}, {now}, {actor})
            ON CONFLICT (tenant_id, post_id, user_id) WHERE deleted_at IS NULL DO NOTHING
            """, ct);
}
