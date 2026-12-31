using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Presence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Push;

/// <summary>Web Push settings (docs/00 D26). Without a VAPID key push is off.</summary>
public sealed record PushOptions
{
    /// <summary>The VAPID private key: the 32-octet P-256 scalar, base64url.</summary>
    public required string VapidPrivateKey { get; init; }

    /// <summary>RFC 8292 "sub": a mailto: or https: contact for push services.</summary>
    public required string Subject { get; init; }

    /// <summary>Push services BlueChat sends to (host suffixes, https only), as browsers use them. An endpoint elsewhere is
    /// refused when a client subscribes: the server never posts to an address a client made up.</summary>
    public IReadOnlyList<string> AllowedHosts { get; init; } =
        ["fcm.googleapis.com", "android.googleapis.com", "updates.push.services.mozilla.com", "push.services.mozilla.com", "notify.windows.com", "push.apple.com"];

    /// <summary>Extra origins allowed as they are (tests run a local push service over http).</summary>
    public IReadOnlyList<string> AllowedOrigins { get; init; } = [];

    public ECDsa SigningKey()
    {
        var d = System.Buffers.Text.Base64Url.DecodeFromChars(VapidPrivateKey);
        return ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = d });
    }

    public bool Allows(Uri endpoint) =>
        AllowedOrigins.Contains(endpoint.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase)
        || (endpoint.Scheme == Uri.UriSchemeHttps && endpoint.IsDefaultPort
            && AllowedHosts.Any(host => endpoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
                || endpoint.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Queues pushes in the caller's unit of work, so they go out only if what caused them commits.</summary>
public sealed class PushOutbox(BlueChatDbContext db)
{
    public void Enqueue(Guid tenantId, Guid userId, PushKind kind, Guid? actorId, Guid? activityId, Guid? messageId, Guid? conversationId = null) =>
        db.PushMessages.Add(new PushMessage
        {
            TenantId = tenantId, UserId = userId, Kind = kind, ActorId = actorId, ActivityId = activityId, MessageId = messageId, ConversationId = conversationId,
        });
}

/// <summary>Sends queued pushes: rows are claimed with <c>FOR UPDATE SKIP LOCKED</c> (any number of nodes), each
/// person's subscriptions get the message encrypted for them (RFC 8291) and signed for (RFC 8292). Nothing is sent to
/// someone using BlueChat right now (they see it in the app) or in Do not disturb unless the sender is on their priority
/// list. A push service that answers 404 or 410 has dropped the subscription, so BlueChat does too.</summary>
public sealed class PushSender(BlueChatDbContext db, HttpClient http, BcSettings settings, PresenceStore presence, ILogger<PushSender> log,
    IEnumerable<Chat.ISenderMask> senderMasks)
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 3;
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<int> ProcessDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (settings.Push is not { } options)
        {
            return 0;
        }

        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var due = await db.PushMessages.FromSql($"""
                SELECT * FROM push.messages
                WHERE deleted_at IS NULL AND next_at <= {now}
                ORDER BY next_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        if (due.Count == 0)
        {
            await transaction.RollbackAsync(ct);
            return 0;
        }

        using var key = options.SigningKey();
        foreach (var message in due)
        {
            // One message's trouble (a database error, anything unexpected) is that message's failed attempt; it must not
            // roll back what the batch already sent, which would send it all again.
            bool done;
            try
            {
                var to = await RecipientAsync(message, ct);
                done = now - message.CreatedAt > Expiry || await ShouldHoldAsync(message, to, now) || await SendAsync(message, to, options, key, now, ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(error, "Push {Message} failed", message.Id);
                done = false;
            }

            if (done || ++message.Attempts >= MaxAttempts)
            {
                message.DeletedAt = now;
            }
            else
            {
                message.NextAt = now + TimeSpan.FromSeconds(30 * message.Attempts);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return due.Count;
    }

    /// <summary>Whose devices get it: the person, or — for a stand-in in another organisation's shared channel (T-073, D92) — the person it
    /// stands for, in their own organisation, by their own settings.</summary>
    private async Task<(Guid TenantId, Guid UserId)> RecipientAsync(PushMessage message, CancellationToken ct) =>
        (await Identity.SharedChannelGuests.HomesAsync(db, [message.UserId], ct)).TryGetValue(message.UserId, out var home)
            ? home : (message.TenantId, message.UserId);

    /// <summary>True when no push should go: the person is using BlueChat now, or is in Do not disturb and the sender is not
    /// on their priority list.</summary>
    private async Task<bool> ShouldHoldAsync(PushMessage message, (Guid TenantId, Guid UserId) to, DateTimeOffset now)
    {
        var devices = await presence.DevicesAsync(to.TenantId, to.UserId, now);
        if (devices.Any(device => device.Active))
        {
            return true;
        }

        var personal = await db.UserSettings.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.TenantId == to.TenantId && item.UserId == to.UserId).Select(item => item.Settings).FirstOrDefaultAsync();
        if (QuietTime.IsQuiet(personal, now))
        {
            return true;
        }

        // "Mute all notifications (except for calls and meetings)" (T-572): calls, missed calls and the calendar still come.
        if (MutedAll(personal, now) && message.Kind != PushKind.Call && !await CallOrMeetingAsync(message))
        {
            return true;
        }

        return await DoNotDisturb.HoldsAsync(db, to.TenantId, to.UserId, message.ActorId, now, CancellationToken.None);
    }

    /// <summary>Muted for good, or paused for a while (T-850: "temporarily pause all notifications ... without changing their existing
    /// notification settings").</summary>
    private static bool MutedAll(string? settingsJson, DateTimeOffset now)
    {
        if (settingsJson is null)
        {
            return false;
        }

        using var doc = JsonDocument.Parse(settingsJson);
        if (doc.RootElement.TryGetProperty("muteAllNotifications", out var value) && value.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        return doc.RootElement.TryGetProperty("notificationsPausedUntil", out var until) && until.ValueKind == JsonValueKind.String
            && until.TryGetDateTimeOffset(out var end) && end > now;
    }

    private async Task<bool> CallOrMeetingAsync(PushMessage message) =>
        message.Kind == PushKind.Activity && message.ActivityId is { } id && await db.ActivityItems.IgnoreQueryFilters().AnyAsync(a => a.Id == id
            && (a.Kind == ActivityKind.MissedCall || a.Kind == ActivityKind.MeetingInvite || a.Kind == ActivityKind.MeetingForwarded
                || a.Kind == ActivityKind.MeetingResponse || a.Kind == ActivityKind.MeetingUpdated || a.Kind == ActivityKind.MeetingCancelled
                || a.Kind == ActivityKind.MeetingStarted || a.Kind == ActivityKind.RoomReleased));

    /// <summary>True when every subscription took the message (or none is left).</summary>
    private async Task<bool> SendAsync(PushMessage message, (Guid TenantId, Guid UserId) to, PushOptions options, ECDsa key, DateTimeOffset now,
        CancellationToken ct)
    {
        var subscriptions = await db.PushSubscriptions.IgnoreQueryFilters()
            .Where(item => item.TenantId == to.TenantId && item.UserId == to.UserId && item.DeletedAt == null).ToListAsync(ct);
        if (subscriptions.Count == 0)
        {
            return true;
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(await ComposeAsync(message, to, ct), Json);
        var allTaken = true;
        foreach (var subscription in subscriptions)
        {
            var endpoint = new Uri(subscription.Endpoint);
            if (!options.Allows(endpoint))
            {
                subscription.DeletedAt = now;
                continue;
            }

            using var serverKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var body = WebPushCrypto.Encrypt(payload, System.Buffers.Text.Base64Url.DecodeFromChars(subscription.P256dh),
                System.Buffers.Text.Base64Url.DecodeFromChars(subscription.Auth), serverKey, RandomNumberGenerator.GetBytes(16));
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            // A call push is useless once the ringing is over (30 s, docs/00 D34); the rest may wait an hour.
            var ttl = message.Kind == PushKind.Call ? Calls.CallSweep.RingFor : Expiry;
            request.Headers.TryAddWithoutValidation("TTL", ((int)ttl.TotalSeconds).ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("Urgency", message.Kind == PushKind.Message ? "normal" : "high");
            request.Headers.TryAddWithoutValidation("Authorization", Vapid.Authorization(endpoint, key, options.Subject, now));
            try
            {
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    subscription.DeletedAt = now;
                }
                else if (!response.IsSuccessStatusCode)
                {
                    allTaken = false;
                    log.LogWarning("Push service answered {Status} for subscription {Subscription}", (int)response.StatusCode, subscription.Id);
                }
                else
                {
                    subscription.LastSuccessAt = now;
                }
            }
            catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // Unreachable or too slow (the client's timeout): tried again later.
                allTaken = false;
                log.LogWarning(error, "Push to subscription {Subscription} failed", subscription.Id);
            }
        }

        return allTaken;
    }

    /// <summary>What the notification says, in the person's language, and where it leads.</summary>
    private async Task<object> ComposeAsync(PushMessage message, (Guid TenantId, Guid UserId) to, CancellationToken ct)
    {
        var settings = await db.UserSettings.IgnoreQueryFilters().Where(item => item.TenantId == to.TenantId && item.UserId == to.UserId)
            .Select(item => item.Settings).FirstOrDefaultAsync(ct);
        var language = settings is { } json ? Language(json) : null;
        // Message text stays out of notifications for someone who turned previews off (T-358).
        var preview = settings is null || Flag(settings, "notificationPreview") != false;
        language ??= await db.Tenants.IgnoreQueryFilters().Where(tenant => tenant.Id == to.TenantId).Select(tenant => tenant.DefaultLocale).FirstOrDefaultAsync(ct);
        var culture = CultureInfo.GetCultureInfo(language ?? "en");
        // An actor nobody can look up is a hidden attendee's stand-in in a meeting chat (T-508).
        var actor = await db.Users.IgnoreQueryFilters().Where(user => user.Id == message.ActorId).Select(user => user.DisplayName).FirstOrDefaultAsync(ct)
            // Someone without an account in a meeting's chat (T-1001) is named as they named themselves.
            ?? await db.Messages.IgnoreQueryFilters().Where(item => item.Id == message.MessageId && item.SenderId == message.ActorId).Select(item => item.GuestName).FirstOrDefaultAsync(ct)
            ?? (message.ActorId is null ? "" : JsonStringLocalizerFactory.Get("chat.hiddenAttendee", culture));
        var text = await db.Messages.IgnoreQueryFilters().Where(item => item.Id == message.MessageId && item.DeletedAt == null)
            .Select(item => new { item.BodyText, item.BodyHtml, item.Mentions, item.ConversationId, item.Sequence }).FirstOrDefaultAsync(ct);
        var activity = message.ActivityId is { } id
            ? await db.ActivityItems.IgnoreQueryFilters().Where(item => item.Id == id).Select(item => new { item.Kind, item.TeamId, item.ChannelId, item.ConversationId, item.MeetingId, item.RecordingId, item.Detail, item.Preview }).FirstOrDefaultAsync(ct)
            : null;
        (string Key, string Detail) words = message.Kind switch
        {
            PushKind.Call => ("push.call", ""),
            PushKind.UrgentReminder => ("push.urgent", ""),
            PushKind.Reminder => ("push.reminder", ""),
            _ when activity is not null => Activity.ActivityWords.Of(activity.Kind, activity.MeetingId, activity.Detail),
            _ => ("push.message", ""),
        };
        // Someone invited by e-mail who proposes another time (T-1010) is known by the address the entry carries.
        if (activity is { Kind: ActivityKind.MeetingResponse, Preview: { } address } && message.ActorId is null)
        {
            actor = address;
        }

        // An app's notification (T-090) names the app and its reason; other entries ignore the second value.
        var title = string.Format(culture, JsonStringLocalizerFactory.Get(words.Key, culture), actor, words.Detail);
        // Which chat of several people it comes from (T-940), as in the app; a group nobody named adds nothing.
        var chatId = text?.ConversationId ?? (message.Kind == PushKind.Call ? message.ConversationId : null);
        var place = chatId is null ? null : await db.Conversations.IgnoreQueryFilters()
            .Where(c => c.Id == chatId && c.ChannelId == null && (c.Type == ConversationType.Group || c.Type == ConversationType.Meeting)).Select(c => c.Title).FirstOrDefaultAsync(ct);
        var from = string.IsNullOrEmpty(place) ? "" : $" · {place}";
        title += from;
        // Another organisation's shared channel opens in the person's own app, from the list of such channels.
        // A reminder on a channel message (T-046) opens its post; one on a chat message falls to the chat link below.
        var reminderPost = message.Kind == PushKind.Reminder && text is not null
            ? await db.Conversations.IgnoreQueryFilters().Where(c => c.Id == text.ConversationId && c.ChannelId != null)
                .Select(c => new { c.TeamId, c.ChannelId }).FirstOrDefaultAsync(ct)
            : null;
        var url = to.TenantId != message.TenantId ? message.Kind == PushKind.Call ? "/calls" : "/teams?external=1"
            : message.Kind == PushKind.Call && message.ConversationId is { } callChat ? $"/chat?c={callChat}"
            : reminderPost is not null ? $"/teams?team={reminderPost.TeamId}&channel={reminderPost.ChannelId}&post={text!.ConversationId}"
            : activity is { Kind: ActivityKind.MissedCall, ConversationId: { } missedChat } ? $"/chat?c={missedChat}"
            : activity is not null && Activity.ActivityPlaces.Path(activity.Kind, activity.MeetingId, activity.RecordingId) is { } own ? own
            : activity is { Kind: ActivityKind.AppNotification, ChannelId: null, ConversationId: { } appChat } ? $"/chat?c={appChat}"
            : activity is { ChannelId: { } channel, TeamId: { } team } ? $"/teams?team={team}&channel={channel}&post={activity.ConversationId}"
            : text is not null ? $"/chat?c={text.ConversationId}&s={text.Sequence}&m={message.MessageId}"
            : activity is { Kind: ActivityKind.Mention, ConversationId: { } noted } ? Activity.ActivityPlaces.Chat(activity.Kind, noted, null)
            : activity?.TeamId is { } teamOnly ? $"/teams?team={teamOnly}" : "/activity";
        // A mention of an attendee whose name this person does not get names only an attendee (T-509).
        var shownText = text is null ? null : await Chat.MentionMasking.TextForAsync(senderMasks, text.ConversationId, text.BodyText, text.BodyHtml, text.Mentions, to.UserId,
            JsonStringLocalizerFactory.Get("chat.hiddenAttendee", culture), ct);
        if (shownText is "" && message.MessageId is { } fileMessage)
        {
            shownText = (await Chat.MessageViews.FileNamesAsync(db, [fileMessage], ct)).GetValueOrDefault(fileMessage, "");
        }

        var body = !preview ? "" : shownText is { } bodyText ? bodyText.Length > 120 ? bodyText[..120] + "…" : bodyText : activity?.Preview ?? "";
        if (message.Kind == PushKind.Call && message.ConversationId is { } ringingChat)
        {
            // The call still ringing in that chat: the notification answers or declines it from its own buttons (T-132).
            var ringing = await db.Calls.IgnoreQueryFilters()
                .Where(c => c.TenantId == message.TenantId && c.ConversationId == ringingChat && c.State != CallState.Ended)
                .OrderByDescending(c => c.CreatedAt).Select(c => new { c.Id, c.ScreenShare }).FirstOrDefaultAsync(ct);
            if (ringing is not null)
            {
                var ringingCall = ringing.Id;
                // Shared from the chat (T-481): an invitation to watch a screen.
                if (ringing.ScreenShare)
                {
                    title = string.Format(culture, JsonStringLocalizerFactory.Get("push.screenShare", culture), actor) + from;
                }

                return new
                {
                    title, body, url, tag = $"call-{ringingCall}",
                    call = new
                    {
                        id = ringingCall,
                        answer = JsonStringLocalizerFactory.Get("push.callAnswer", culture),
                        decline = JsonStringLocalizerFactory.Get("push.callDecline", culture),
                    },
                };
            }
        }

        // A reminder takes the place of the message's notification and alerts again (renotify).
        return new
        {
            title, body, url, tag = message.MessageId?.ToString() ?? message.ActivityId?.ToString() ?? message.ConversationId?.ToString(),
            renotify = message.Kind == PushKind.UrgentReminder,
        };
    }

    private static bool? Flag(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Language(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("language", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed class PushWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PushWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<PushSender>();
                while (await sender.ProcessDueAsync(clock.GetUtcNow(), stoppingToken) == PushSender.BatchSize)
                {
                    // A full batch: more may be waiting.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Push pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
