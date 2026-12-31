using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Mail;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Presence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Activity;

/// <summary>Which feed entries a person may still see (shared by the feed and the digest, docs/00 D24).</summary>
public static class ActivityVisibility
{
    public static IQueryable<ActivityItem> Visible(BlueChatDbContext db, Guid userId, DateTimeOffset now)
    {
        var from = now - ActivityFeed.Retention;
        var channels = ChannelReaders.Readable(db, userId);
        return db.ActivityItems.Where(item => item.UserId == userId && item.CreatedAt > from
            // Being made someone's delegate (T-530) points at nothing to read.
            && (item.Kind == ActivityKind.AddedAsDelegate
            // A shared recap (T-881): while the share stands.
            || (item.Kind == ActivityKind.RecapShared && db.MeetingRecapShares.Any(share => share.MeetingId == item.MeetingId && share.UserId == userId))
            // A request for my recap (T-882): until it is answered.
            || (item.Kind == ActivityKind.RecapAccessRequested && db.MeetingRecapAccessRequests.Any(r => r.MeetingId == item.MeetingId && r.UserId == item.ActorId))
            // A recording shared with me (T-883): while the share stands.
            || (item.Kind == ActivityKind.RecordingShared && db.RecordingShares.Any(share => share.RecordingId == item.RecordingId && share.UserId == userId))
            // Mentioned in a meeting's notes (T-982): while the person can open them, in its chat or not.
            || (item.Kind == ActivityKind.Mention && item.MeetingId != null && db.Meetings.Any(meeting => meeting.Id == item.MeetingId
                && (meeting.OrganizerId == userId || db.MeetingInvitees.Any(i => i.MeetingId == meeting.Id && i.UserId == userId)
                    || db.ConversationMembers.Any(m => m.ConversationId == meeting.ConversationId && m.UserId == userId && m.LeftAt == null))))
            || (!(item.Kind == ActivityKind.Mention && item.MeetingId != null) && item.Kind != ActivityKind.RecapShared && item.Kind != ActivityKind.RecapAccessRequested && item.Kind != ActivityKind.RecordingShared && (item.MessageId == null || db.Messages.Any(message => message.Id == item.MessageId && message.DeletedAt == null))
            && (item.ChannelId != null
                ? channels.Any(channel => channel.Id == item.ChannelId)
                : item.ConversationId != null
                    // In the chat still; an entry about a message only when that message is in what the person may read. Entries without a
                    // message (a missed call, a meeting invitation) need membership alone (BUG-082).
                    ? db.ConversationMembers.Any(member => member.ConversationId == item.ConversationId && member.UserId == userId && member.LeftAt == null
                        && (item.MessageId == null || db.Messages.Any(message => message.Id == item.MessageId && message.Sequence >= member.HistoryFromSequence)))
                    : db.TeamMembers.Any(member => member.TeamId == item.TeamId && member.UserId == userId) && db.Teams.Any(team => team.Id == item.TeamId)))));
    }
}

/// <summary>A mention in a meeting's notes (T-982) is a mention with a meeting: how pushes and emails word it, and where it opens.</summary>
public static class NoteMention
{
    public static bool Is(ActivityKind kind, Guid? meetingId) => kind == ActivityKind.Mention && meetingId is not null;
}

/// <summary>Where pushes and emails open the entries that belong to no chat or channel, as the feed itself does (web activityTarget, BUG-359).</summary>
public static class ActivityPlaces
{
    public static string? Path(ActivityKind kind, Guid? meetingId, Guid? recordingId) => kind switch
    {
        ActivityKind.RecordingShared when recordingId is not null => $"/recordings/{recordingId}",
        ActivityKind.RecapShared or ActivityKind.RecapAccessRequested when meetingId is not null => $"/calendar?recap={meetingId}",
        ActivityKind.Mention when meetingId is not null => $"/calendar?notes={meetingId}",
        ActivityKind.MeetingInvite or ActivityKind.MeetingForwarded or ActivityKind.MeetingResponse or ActivityKind.MeetingUpdated or ActivityKind.MeetingCancelled
            or ActivityKind.RoomReleased => "/calendar",
        ActivityKind.AddedAsDelegate => "/settings",
        _ => null,
    };

    /// <summary>The chat an entry is in: at its message, or at its notes for someone mentioned there (T-1023).</summary>
    public static string Chat(ActivityKind kind, Guid conversationId, Guid? messageId) =>
        $"/chat?c={conversationId}" + (messageId is { } message ? $"&m={message}" : kind == ActivityKind.Mention ? "&notes=1" : "");
}

/// <summary>How pushes and emails say a feed entry: the text's key, and the second value in it (BUG-358).</summary>
public static class ActivityWords
{
    public static (string Key, string Detail) Of(ActivityKind kind, Guid? meetingId, string? detail)
    {
        if (NoteMention.Is(kind, meetingId))
        {
            return ("push.notemention", detail ?? "");
        }

        // An answer to an invitation keeps which one before the title: "3|Planning".
        if (kind == ActivityKind.MeetingResponse && detail?.Split('|', 2) is [var answer, var title])
        {
            return (answer switch
            {
                "1" => "push.meetingresponse.accepted",
                "2" => "push.meetingresponse.tentative",
                "3" => "push.meetingresponse.declined",
                "4" => "push.meetingresponse.followed",
                "5" => "push.meetingresponse.proposed",
                _ => "push.meetingresponse",
            }, title);
        }

        return ($"push.{kind.ToString().ToLowerInvariant()}", detail ?? "");
    }
}

/// <summary>"Missed activity emails" (T-097). Microsoft Support (change-how-often-you-receive-missed-activity-emails,
/// read 2026-11-30): an email "summarizing your missed activity" for when "you've been away"; "By default, you'll receive
/// a missed activity email once every hour"; the options are once every hour, daily and off. Missed here: feed entries
/// not read, newer than the last email and the last visit to the feed, at least <see cref="Grace"/> old, while the person
/// has no device in use.</summary>
public sealed class MissedDigest(IServiceScopeFactory scopes, BcSettings settings, PresenceStore presence, TimeProvider clock, ILogger<MissedDigest> log,
    int pageSize = MissedDigest.BatchSize)
{
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);
    public const int MaxEntries = 20;
    public const int BatchSize = 200;

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (settings.Smtp is null)
        {
            return 0;
        }

        // Everyone with something unread is looked at, page by page (keyset on tenant and user), so people who get nothing
        // this time (email off, in the app, sent recently) never keep others from their turn.
        var sent = 0;
        (Guid TenantId, Guid UserId)? after = null;
        while (true)
        {
            List<(Guid TenantId, Guid UserId)> candidates;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
                var recent = now - TimeSpan.FromDays(1);
                var rows = db.ActivityItems.IgnoreQueryFilters()
                    .Where(item => item.DeletedAt == null && item.ReadAt == null && item.CreatedAt > recent && item.CreatedAt <= now - Grace);
                if (after is { } last)
                {
                    rows = rows.Where(item => item.TenantId.CompareTo(last.TenantId) > 0 || (item.TenantId == last.TenantId && item.UserId.CompareTo(last.UserId) > 0));
                }

                candidates = (await rows.Select(item => new { item.TenantId, item.UserId }).Distinct()
                        .OrderBy(item => item.TenantId).ThenBy(item => item.UserId).Take(pageSize).ToListAsync(ct))
                    .Select(item => (item.TenantId, item.UserId)).ToList();
            }

            foreach (var (tenantId, userId) in candidates)
            {
                try
                {
                    if (await SendOneAsync(tenantId, userId, now, ct))
                    {
                        sent++;
                    }
                }
                catch (Exception error) when (error is SmtpException or IOException or System.Net.Sockets.SocketException
                    or System.Security.Authentication.AuthenticationException || (error is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    log.LogWarning(error, "Missed activity email to {User} failed", userId);
                }
            }

            if (candidates.Count < pageSize)
            {
                return sent;
            }

            after = candidates[^1];
        }
    }

    private async Task<bool> SendOneAsync(Guid tenantId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenantId, null);
        var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(item => item.Id == userId && item.Status == UserStatus.Active, ct);
        if (user?.Email is not { } email)
        {
            return false;
        }

        var personal = await db.UserSettings.AsNoTracking().Where(item => item.UserId == userId).Select(item => item.Settings).FirstOrDefaultAsync(ct);
        var interval = Frequency(personal);
        if (interval is null || (await presence.DevicesAsync(tenantId, userId, now)).Any(device => device.Active))
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One email per person at a time, whichever node runs this.
        await UserLock.AcquireAsync(db, tenantId, userId, "missed-digest", ct);
        var digest = await db.ActivityDigests.FirstOrDefaultAsync(item => item.UserId == userId, ct);
        if (digest is not null && digest.LastSentAt + interval > now)
        {
            return false;
        }

        var seen = await db.ActivitySeen.Where(item => item.UserId == userId).Select(item => (DateTimeOffset?)item.SeenAt).FirstOrDefaultAsync(ct);
        var since = new[] { digest?.LastSentAt, seen, now - TimeSpan.FromDays(1) }.Max()!.Value;
        var items = await (from item in ActivityVisibility.Visible(db, userId, now).AsNoTracking()
                           where item.ReadAt == null && item.CreatedAt > since && item.CreatedAt <= now - Grace
                           orderby item.CreatedAt descending
                           select new
                           {
                               item.Kind, item.CreatedAt, item.ConversationId, item.TeamId, item.ChannelId, item.MessageId, item.MeetingId, item.RecordingId, item.Detail, item.Preview, item.ActorId,
                               Actor = db.Users.Where(person => person.Id == item.ActorId).Select(person => person.DisplayName).FirstOrDefault(),
                               Text = db.Messages.Where(message => message.Id == item.MessageId).Select(message => message.BodyText).FirstOrDefault(),
                               Html = db.Messages.Where(message => message.Id == item.MessageId).Select(message => message.BodyHtml).FirstOrDefault(),
                               Mentions = db.Messages.Where(message => message.Id == item.MessageId).Select(message => message.Mentions).FirstOrDefault(),
                               Team = db.Teams.Where(team => team.Id == item.TeamId).Select(team => team.Name).FirstOrDefault(),
                               Channel = db.Channels.Where(channel => channel.Id == item.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
                               Chat = db.Conversations.Where(conversation => conversation.Id == item.ConversationId && conversation.ChannelId == null).Select(conversation => conversation.Title).FirstOrDefault(),
                           }).Take(MaxEntries + 1).ToListAsync(ct);
        if (items.Count == 0)
        {
            return false;
        }

        var language = Language(personal) ?? await db.Tenants.Where(tenant => tenant.Id == tenantId).Select(tenant => tenant.DefaultLocale).FirstOrDefaultAsync(ct) ?? "en";
        var culture = CultureInfo.GetCultureInfo(language);
        string T(string key) => JsonStringLocalizerFactory.Get(key, culture);
        var shown = items.Take(MaxEntries).ToList();
        var subject = string.Format(culture, T("digest.subject"), items.Count > MaxEntries ? $"{MaxEntries}+" : items.Count.ToString(culture));
        var text = new StringBuilder(T("digest.intro")).Append("\r\n\r\n");
        var html = new StringBuilder("<!doctype html><html><body style=\"font-family:system-ui,sans-serif\"><p>")
            .Append(WebUtility.HtmlEncode(T("digest.intro"))).Append("</p><ul>");
        // In a meeting chat hiding attendee names (T-509), an actor nobody can look up is a hidden attendee's stand-in.
        var senderMasks = scope.ServiceProvider.GetServices<Chat.ISenderMask>().ToList();
        var files = await Chat.MessageViews.FileNamesAsync(db, shown.Where(item => item.Text is "" && item.MessageId is not null).Select(item => item.MessageId!.Value).ToList(), ct);
        foreach (var item in shown)
        {
            var actor = item.Actor ?? (item.ActorId is null ? (item.Kind == ActivityKind.MeetingResponse ? item.Preview : null) ?? "" : T("chat.hiddenAttendee"));
            var words = ActivityWords.Of(item.Kind, item.MeetingId, item.Detail);
            var line = string.Format(culture, T(words.Key), actor, words.Detail);
            var place = NoteMention.Is(item.Kind, item.MeetingId) ? null : item.Channel is not null ? $"{item.Team} · {item.Channel}" : item.Chat ?? item.Team;
            var shownText = item.Text is null || item.ConversationId is not { } chat ? item.Text
                : await Chat.MentionMasking.TextForAsync(senderMasks, chat, item.Text, item.Html ?? "", item.Mentions, userId, T("chat.hiddenAttendee"), ct);
            var preview = shownText is null ? item.Preview : shownText.Length == 0 && item.MessageId is { } only && files.TryGetValue(only, out var names) ? names : shownText.Length > 160 ? shownText[..160] + "…" : shownText;
            var url = settings.WebUrl + (ActivityPlaces.Path(item.Kind, item.MeetingId, item.RecordingId) is { } own ? own
                : item.ChannelId is not null ? $"/teams?team={item.TeamId}&channel={item.ChannelId}&post={item.ConversationId}"
                : item.ConversationId is { } inChat ? ActivityPlaces.Chat(item.Kind, inChat, item.MessageId) : $"/teams?team={item.TeamId}");
            text.Append("- ").Append(line).Append(place is null ? "" : $" ({place})").Append(preview is null ? "" : $": {preview}").Append("\r\n  ").Append(url).Append("\r\n");
            html.Append("<li><a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">").Append(WebUtility.HtmlEncode(line)).Append("</a>")
                .Append(place is null ? "" : $" <small>({WebUtility.HtmlEncode(place)})</small>")
                .Append(preview is null ? "" : $"<br><span>{WebUtility.HtmlEncode(preview)}</span>").Append("</li>");
        }

        // Unread chats beside the feed (T-097): how many chats wait, muted ones aside, with a way to them.
        var unreadChats = await (from member in db.ConversationMembers.AsNoTracking()
                                 join conversation in db.Conversations.AsNoTracking() on member.ConversationId equals conversation.Id
                                 where member.UserId == userId && member.LeftAt == null && conversation.Type != ConversationType.ChannelThread
                                     && (member.MutedUntil == null || member.MutedUntil <= now)
                                     && (member.MarkedUnread || db.Messages.Any(message => message.ConversationId == conversation.Id
                                         && message.Sequence > member.LastReadSequence && message.Sequence >= member.HistoryFromSequence
                                         && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                                         && message.SenderId != userId))
                                 select member.ConversationId).CountAsync(ct);
        if (unreadChats > 0)
        {
            var chatUrl = settings.WebUrl + "/chat";
            var line = string.Format(culture, T("digest.unreadChats"), unreadChats);
            text.Append("\r\n").Append(line).Append("\r\n  ").Append(chatUrl).Append("\r\n");
            html.Append("</ul><p><a href=\"").Append(WebUtility.HtmlEncode(chatUrl)).Append("\">").Append(WebUtility.HtmlEncode(line)).Append("</a></p><ul>");
        }

        var settingsUrl = settings.WebUrl + "/settings";
        text.Append("\r\n").Append(string.Format(culture, T("digest.footer"), settingsUrl)).Append("\r\n");
        html.Append("</ul><p><small>").Append(WebUtility.HtmlEncode(string.Format(culture, T("digest.footer"), settingsUrl))).Append("</small></p></body></html>");
        await new SmtpSender(settings.Smtp!, clock).SendAsync(new MailMessage(email, subject, text.ToString(), html.ToString()), ct);

        if (digest is null)
        {
            db.ActivityDigests.Add(new ActivityDigest { UserId = userId, LastSentAt = now });
        }
        else
        {
            digest.LastSentAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>"hourly" (the default), "daily" or "off" in the person's settings.</summary>
    public static TimeSpan? Frequency(string? settingsJson)
    {
        var value = Property(settingsJson, "missedActivityEmail") ?? "hourly";
        return value switch { "off" => null, "daily" => TimeSpan.FromDays(1), _ => TimeSpan.FromHours(1) };
    }

    /// <summary>The language someone chose in their settings; null: their organisation's.</summary>
    public static string? Language(string? settingsJson) => Property(settingsJson, "language");

    private static string? Property(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed class MissedDigestWorker(MissedDigest digest, TimeProvider clock, ILogger<MissedDigestWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await digest.RunAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Missed activity pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
