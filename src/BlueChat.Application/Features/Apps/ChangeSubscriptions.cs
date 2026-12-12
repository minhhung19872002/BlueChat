using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Apps;

public sealed record ChangeSubscriptionDto(Guid Id, string Resource, string ChangeType, string NotificationUrl, string? ClientState,
    DateTimeOffset ExpirationDateTime, string ApplicationId, string? LifecycleNotificationUrl = null);

/// <summary>Which resources the caller's token may subscribe to (D89): chats by chat.read/write, channels by channel.messages.read.</summary>
public sealed record SubscriptionRights(string ClientId, bool Chats, bool Channels);

/// <summary>
/// Subscribes an application, for the signed-in person, to messages created, updated or deleted in one chat or channel (T-215, D90),
/// as Microsoft Graph does for chatMessage: the address is first checked with a validation token it must echo within 10 seconds.
/// </summary>
public sealed record CreateChangeSubscription(string Resource, string ChangeType, string NotificationUrl, string? ClientState,
    DateTimeOffset ExpirationDateTime, SubscriptionRights Rights, string? LifecycleNotificationUrl = null) : IRequest<ChangeSubscriptionDto>;

public sealed record GetChangeSubscriptions(string ClientId) : IRequest<IReadOnlyList<ChangeSubscriptionDto>>;

public sealed record RenewChangeSubscription(Guid Id, DateTimeOffset ExpirationDateTime, string ClientId) : IRequest<ChangeSubscriptionDto>;

public sealed record DeleteChangeSubscription(Guid Id, string ClientId) : IRequest;

/// <summary>Answers a reauthorizationRequired (Graph <c>POST /subscriptions/{id}/reauthorize</c>, 204): the caller's token and their
/// right to the chat or channel are checked again; the expiry stays as it was.</summary>
public sealed record ReauthorizeChangeSubscription(Guid Id, SubscriptionRights Rights) : IRequest;

public static partial class ChangeSubscriptionRules
{
    /// <summary>Graph subscription resource (learn.microsoft.com/graph/api/resources/subscription, updated 2026-09-17, read 2026-12-13):
    /// lifecycleNotificationUrl is "Required for Teams resources if the expirationDateTime value is more than 1 hour from now", and a
    /// Teams chatMessage subscription lasts at most "4,320 minutes (three days)".</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(1);

    public static readonly TimeSpan MaxLifetimeWithLifecycle = TimeSpan.FromMinutes(4320);

    /// <summary>Lifecycle events (learn.microsoft.com/graph/change-notifications-lifecycle-events, updated 2026-04-07, read 2026-12-13):
    /// reauthorizationRequired "when a subscription is about to expire", and subscriptionRemoved when the subscription is removed. Graph
    /// names no lead time and warns "Don't assume the frequency"; BlueChat challenges in the last hour, every 15 minutes, until renewed.</summary>
    public static readonly TimeSpan ChallengeWithin = TimeSpan.FromHours(1);

    public static readonly TimeSpan ChallengeEvery = TimeSpan.FromMinutes(15);

    public const string Reauthorize = "reauthorizationRequired";

    public const string Removed = "subscriptionRemoved";

    internal static TimeSpan Longest(ChangeSubscription s) => s.LifecycleNotificationUrl is null ? MaxLifetime : MaxLifetimeWithLifecycle;

    public const int MaxPerPerson = 25;

    public static readonly string[] ChangeTypes = ["created", "updated", "deleted"];

    [GeneratedRegex("^/chats/(?<chat>[0-9a-fA-F-]{36})/messages$")]
    public static partial Regex Chat();

    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/(?<channel>[0-9a-fA-F-]{36})/messages$")]
    public static partial Regex Channel();

    /// <summary>Graph's user-level resource, delegated with Chat.Read or Chat.ReadWrite (teams-changenotifications-chatmessage, updated
    /// 2026-04-03, read 2026-12-13); a delegated token sees only its own person's chats, so the id must be the caller's.</summary>
    [GeneratedRegex("^/users/(?<user>[0-9a-fA-F-]{36})/chats/getAllMessages$")]
    public static partial Regex UserChats();

    [GeneratedRegex("^/chats/(?<chat>[0-9a-fA-F-]{36})/messages/")]
    internal static partial Regex ChatOfResource();

    [GeneratedRegex("^mentions/any\\(u: ?u/mentioned/user/id eq '(?<user>[0-9a-fA-F-]{36})'\\)$")]
    private static partial Regex MentionsFilter();

    /// <summary>
    /// The resource's path and its one optional query, as Graph's chatMessage page allows (read 2026-12-13): "keyword-based search via
    /// the $search query parameter" for chat, channel and user-level subscriptions, and, for chats and channels, "$filter=mentions/any(u:
    /// u/mentioned/user/id eq '…')" for "messages where a specific user has been mentioned". Null when the query is anything else.
    /// </summary>
    public static (string Path, string? Search, Guid? Mentioned)? Split(string resource)
    {
        var at = resource.IndexOf('?', StringComparison.Ordinal);
        if (at < 0)
        {
            return (resource, null, null);
        }

        var path = resource[..at];
        var query = resource[(at + 1)..];
        var eq = query.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0 || query.Contains('&', StringComparison.Ordinal))
        {
            return null;
        }

        var (name, value) = (query[..eq], Uri.UnescapeDataString(query[(eq + 1)..].Replace('+', ' ')).Trim());
        if (name == "$search")
        {
            value = value.Trim('"');
            return value.Length is > 0 and <= 100 ? (path, value, null) : null;
        }

        return name == "$filter" && !UserChats().IsMatch(path) && MentionsFilter().Match(value) is { Success: true } m
            ? (path, null, Guid.Parse(m.Groups["user"].Value))
            : null;
    }

    /// <summary>Whether a changed message passes the subscription's query.</summary>
    internal static bool Passes(string? search, Guid? mentioned, StoredMessage message) =>
        (search is null || message.BodyText.Contains(search, StringComparison.OrdinalIgnoreCase))
        && (mentioned is null || (message.Mentions ?? []).Any(m => m.Kind == MessageMention.User && m.UserId == mentioned));

    public static bool IsChangeType(string value) =>
        value.Split(',', StringSplitOptions.TrimEntries).All(ChangeTypes.Contains) && value.Split(',').Length is > 0 and <= 3;

    internal static string Normalise(string value) =>
        string.Join(',', ChangeTypes.Where(type => value.Split(',', StringSplitOptions.TrimEntries).Contains(type)));

    internal static ChangeSubscriptionDto ToDto(ChangeSubscription s) =>
        new(s.Id, s.Resource, s.ChangeTypes, s.NotificationUrl, s.ClientState, s.ExpiresAt, s.ClientId, s.LifecycleNotificationUrl);

    /// <summary>Queues a lifecycle notification (only for a subscription with a lifecycle address).</summary>
    internal static void QueueLifecycle(BlueChatDbContext db, ChangeSubscription s, string lifecycleEvent, DateTimeOffset now)
    {
        if (s.LifecycleNotificationUrl is not null)
        {
            db.ChangeNotifications.Add(new ChangeNotification
            {
                TenantId = s.TenantId, SubscriptionId = s.Id, ChangeType = "lifecycle", LifecycleEvent = lifecycleEvent, Resource = s.Resource, DueAt = now,
            });
        }
    }
}

public sealed class CreateChangeSubscriptionValidator : AbstractValidator<CreateChangeSubscription>
{
    public CreateChangeSubscriptionValidator()
    {
        RuleFor(r => r.Resource).NotEmpty().MaximumLength(300).Must(r => ChangeSubscriptionRules.Split(r) is { } split
                && (ChangeSubscriptionRules.Chat().IsMatch(split.Path) || ChangeSubscriptionRules.Channel().IsMatch(split.Path)
                    || ChangeSubscriptionRules.UserChats().IsMatch(split.Path)))
            .WithErrorCode("subscription_resource_invalid");
        RuleFor(r => r.ChangeType).NotEmpty().Must(ChangeSubscriptionRules.IsChangeType).WithErrorCode("subscription_change_type_invalid");
        RuleFor(r => r.NotificationUrl).NotEmpty().Must(url => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"
            && url.Length <= 2048).WithErrorCode("subscription_url_invalid");
        RuleFor(r => r.LifecycleNotificationUrl).Must(url => url is null || (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"
            && url.Length <= 2048)).WithErrorCode("subscription_url_invalid");
        RuleFor(r => r.ClientState).MaximumLength(128);
    }
}

/// <summary>Checks a notification address the way Graph does: POST ?validationToken=…, the decoded token back as text/plain, within 10 s.</summary>
public sealed class SubscriptionAddresses(OutgoingWebhookSender sender)
{
    public async Task ValidateAsync(string url, CancellationToken ct)
    {
        var token = "bcv-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + " ok";
        var target = url + (url.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "validationToken=" + Uri.EscapeDataString(token);
        string answer;
        try
        {
            answer = await sender.PostAsync(target, "text/plain", [], null, TimeSpan.FromSeconds(10), ct);
        }
        catch (InvalidOperationException)
        {
            throw AppException.BadRequest("subscription_validation_failed");
        }

        if (answer != token)
        {
            throw AppException.BadRequest("subscription_validation_failed");
        }
    }
}

public sealed class CreateChangeSubscriptionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, SubscriptionAddresses addresses,
    TimeProvider clock) : IRequestHandler<CreateChangeSubscription, ChangeSubscriptionDto>
{
    public async Task<ChangeSubscriptionDto> Handle(CreateChangeSubscription request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (path, search, mentioned) = ChangeSubscriptionRules.Split(request.Resource)!.Value;
        var subscription = new ChangeSubscription
        {
            Search = search, MentionedUserId = mentioned,
            UserId = currentUser.UserId, ClientId = request.Rights.ClientId, Resource = request.Resource,
            ChangeTypes = ChangeSubscriptionRules.Normalise(request.ChangeType), NotificationUrl = request.NotificationUrl,
            ClientState = request.ClientState, ExpiresAt = request.ExpirationDateTime, LifecycleNotificationUrl = request.LifecycleNotificationUrl,
        };
        if (request.ExpirationDateTime <= now || request.ExpirationDateTime > now + ChangeSubscriptionRules.Longest(subscription))
        {
            throw AppException.BadRequest("subscription_expiration_invalid");
        }

        if (ChangeSubscriptionRules.UserChats().Match(path) is { Success: true } user)
        {
            if (!request.Rights.Chats)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            if (Guid.Parse(user.Groups["user"].Value) != currentUser.UserId)
            {
                throw AppException.Forbidden("subscription_user_not_self");
            }

            subscription.AllChats = true;
        }
        else if (ChangeSubscriptionRules.Chat().Match(path) is { Success: true } chat)
        {
            if (!request.Rights.Chats)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            var id = Guid.Parse(chat.Groups["chat"].Value);
            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == id && m.UserId == currentUser.UserId && m.LeftAt == null, ct)
                || !await db.Conversations.AnyAsync(c => c.Id == id && c.Type != ConversationType.ChannelThread, ct))
            {
                throw AppException.NotFound("conversation_not_found");
            }

            subscription.ConversationId = id;
        }
        else
        {
            if (!request.Rights.Channels)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            var match = ChangeSubscriptionRules.Channel().Match(path);
            var (team, channel) = await channels.RequireChannelAsync(Guid.Parse(match.Groups["team"].Value), Guid.Parse(match.Groups["channel"].Value),
                write: false, ct);
            (subscription.TeamId, subscription.ChannelId) = (team.Id, channel.Id);
        }

        if (await db.ChangeSubscriptions.CountAsync(s => s.UserId == currentUser.UserId && s.ExpiresAt > now, ct) >= ChangeSubscriptionRules.MaxPerPerson)
        {
            throw new AppException(429, "subscription_limit");
        }

        await addresses.ValidateAsync(request.NotificationUrl, ct);
        // "you must validate both lifecycleNotificationUrl and notificationUrl endpoints" (Graph lifecycle events page).
        if (request.LifecycleNotificationUrl is { } lifecycle && lifecycle != request.NotificationUrl)
        {
            await addresses.ValidateAsync(lifecycle, ct);
        }

        db.ChangeSubscriptions.Add(subscription);
        await db.SaveChangesAsync(ct);
        return ChangeSubscriptionRules.ToDto(subscription);
    }
}

public sealed class GetChangeSubscriptionsHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetChangeSubscriptions, IReadOnlyList<ChangeSubscriptionDto>>
{
    public async Task<IReadOnlyList<ChangeSubscriptionDto>> Handle(GetChangeSubscriptions request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return (await db.ChangeSubscriptions.AsNoTracking()
                .Where(s => s.UserId == currentUser.UserId && s.ClientId == request.ClientId && s.ExpiresAt > now).OrderBy(s => s.CreatedAt).ToListAsync(ct))
            .Select(ChangeSubscriptionRules.ToDto).ToList();
    }
}

public sealed class RenewChangeSubscriptionHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<RenewChangeSubscription, ChangeSubscriptionDto>
{
    public async Task<ChangeSubscriptionDto> Handle(RenewChangeSubscription request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // "Expired subscriptions are deleted": one past its time cannot be renewed.
        var subscription = await db.ChangeSubscriptions.FirstOrDefaultAsync(s => s.Id == request.Id && s.UserId == currentUser.UserId
                && s.ClientId == request.ClientId && s.ExpiresAt > now, ct)
            ?? throw AppException.NotFound("subscription_not_found");
        if (request.ExpirationDateTime <= now || request.ExpirationDateTime > now + ChangeSubscriptionRules.Longest(subscription))
        {
            throw AppException.BadRequest("subscription_expiration_invalid");
        }

        subscription.ExpiresAt = request.ExpirationDateTime;
        await db.SaveChangesAsync(ct);
        return ChangeSubscriptionRules.ToDto(subscription);
    }
}

public sealed class ReauthorizeChangeSubscriptionHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess channels, TimeProvider clock)
    : IRequestHandler<ReauthorizeChangeSubscription>
{
    public async Task Handle(ReauthorizeChangeSubscription request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var subscription = await db.ChangeSubscriptions.FirstOrDefaultAsync(s => s.Id == request.Id && s.UserId == currentUser.UserId
                && s.ClientId == request.Rights.ClientId && s.ExpiresAt > now, ct)
            ?? throw AppException.NotFound("subscription_not_found");
        if (subscription.AllChats)
        {
            if (!request.Rights.Chats)
            {
                throw AppException.Forbidden("insufficient_scope");
            }
        }
        else if (subscription.ConversationId is { } chat)
        {
            if (!request.Rights.Chats)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == currentUser.UserId && m.LeftAt == null, ct))
            {
                throw AppException.NotFound("conversation_not_found");
            }
        }
        else
        {
            if (!request.Rights.Channels)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            await channels.RequireChannelAsync(subscription.TeamId!.Value, subscription.ChannelId!.Value, write: false, ct);
        }

        subscription.ChallengedAt = now;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class DeleteChangeSubscriptionHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteChangeSubscription>
{
    public async Task Handle(DeleteChangeSubscription request, CancellationToken ct)
    {
        var subscription = await db.ChangeSubscriptions.FirstOrDefaultAsync(s => s.Id == request.Id && s.UserId == currentUser.UserId
                && s.ClientId == request.ClientId, ct)
            ?? throw AppException.NotFound("subscription_not_found");
        subscription.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Wakes the notifier when something is queued (it also looks every few seconds on its own).</summary>
public sealed class ChangeNotificationSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0);

    public void Wake()
    {
        if (_signal.CurrentCount == 0)
        {
            _signal.Release();
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

    public void Dispose() => _signal.Dispose();
}

/// <summary>Queues one notification for each live subscription of the chat or channel that wants this kind of change.</summary>
public sealed class ChangeSubscriptionListener(BlueChatDbContext db, ChangeNotificationSignal signal, TimeProvider clock) : IMessageChangeListener
{
    public async Task ChangedAsync(StoredMessage message, string changeType, CancellationToken ct)
    {
        var place = await db.Conversations.AsNoTracking().Where(c => c.Id == message.ConversationId)
            .Select(c => new { c.Type, c.TeamId, c.ChannelId }).SingleOrDefaultAsync(ct);
        if (place is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var chat = place.Type != ConversationType.ChannelThread;
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.ExpiresAt > now && (s.ConversationId == message.ConversationId || (place.ChannelId != null && s.ChannelId == place.ChannelId)
                || (s.AllChats && chat && db.ConversationMembers.Any(m => m.ConversationId == message.ConversationId && m.UserId == s.UserId && m.LeftAt == null))))
            .Select(s => new { s.Id, s.ChangeTypes, s.Search, s.MentionedUserId }).ToListAsync(ct);
        var wanted = subscriptions.Where(s => s.ChangeTypes.Split(',').Contains(changeType)
            && ChangeSubscriptionRules.Passes(s.Search, s.MentionedUserId, message)).ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var resource = place.Type == ConversationType.ChannelThread
            ? $"/teams/{place.TeamId}/channels/{place.ChannelId}/posts/{message.ConversationId}/messages/{message.Id}"
            : $"/chats/{message.ConversationId}/messages/{message.Id}";
        db.ChangeNotifications.AddRange(wanted.Select(s => new ChangeNotification
        {
            SubscriptionId = s.Id, ChangeType = changeType, Resource = resource, MessageId = message.Id, DueAt = now,
        }));
        await db.SaveChangesAsync(ct);
        signal.Wake();
    }
}

/// <summary>
/// Delivers one notification (D90), Graph's shape without resource data: <c>{"value":[{subscriptionId, changeType, clientState,
/// subscriptionExpirationDateTime, resource, resourceData:{id}, tenantId}]}</c>. Only while the person may still read the place; a
/// failed delivery is tried again with growing waits for up to four hours, then dropped ("Dropped notifications can't be recovered").
/// </summary>
public sealed class ChangeNotificationDispatch(BlueChatDbContext db, JobIdentity identity, ChannelPostAccess channels, OutgoingWebhookSender sender,
    TimeProvider clock, ILogger<ChangeNotificationDispatch> log)
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(4);

    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        ChangeNotification? item;
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            item = await db.ChangeNotifications.FromSql($"""
                    SELECT n.* FROM chat.change_notifications n WHERE n.done = false AND n.deleted_at IS NULL AND n.due_at <= {now}
                    ORDER BY n.created_at LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(ct);
            if (item is null)
            {
                return false;
            }

            await db.ChangeNotifications.IgnoreQueryFilters().Where(n => n.Id == item.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.DueAt, now.AddMinutes(2)).SetProperty(n => n.Attempts, n => n.Attempts + 1), ct);
            await transaction.CommitAsync(ct);
        }

        string? error = null;
        var final = false;
        try
        {
            final = !await DeliverAsync(item, ct);
        }
        catch (InvalidOperationException failure)
        {
            error = failure.Message;
        }

        var attempts = item.Attempts + 1;
        var done = error is null || final || now - item.CreatedAt > GiveUpAfter;
        await db.ChangeNotifications.IgnoreQueryFilters().Where(n => n.Id == item.Id).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.Done, done).SetProperty(n => n.Error, error)
            .SetProperty(n => n.DueAt, clock.GetUtcNow().AddSeconds(Math.Min(1800, 10 * Math.Pow(2, attempts)))), ct);
        if (error is not null)
        {
            log.LogInformation("Change notification {Item} failed ({Error}){Final}", item.Id, error, done ? ", dropped" : ", tried again later");
        }

        return true;
    }

    /// <summary>False when there is nothing to deliver any more (the subscription ended, or the person cannot read the place).</summary>
    private async Task<bool> DeliverAsync(ChangeNotification item, CancellationToken ct)
    {
        if (item.LifecycleEvent is { } lifecycleEvent)
        {
            return await DeliverLifecycleAsync(item, lifecycleEvent, ct);
        }

        var subscription = await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == item.SubscriptionId && s.DeletedAt == null, ct);
        if (subscription is null || subscription.ExpiresAt <= clock.GetUtcNow())
        {
            return false;
        }

        if (await identity.ActAsAsync(subscription.TenantId, subscription.UserId, ct) != ResolveFailure.None
            || (!subscription.AllChats && !await MayReadAsync(subscription, ct)))
        {
            // The person can no longer read the place (left, removed, account off): Graph removes such a subscription and says so.
            await RemoveAsync(subscription.Id, ct);
            return false;
        }

        // All the person's chats: a chat they have left since is skipped, the subscription stays.
        if (subscription.AllChats)
        {
            var of = ChangeSubscriptionRules.ChatOfResource().Match(item.Resource);
            var chatId = of.Success ? Guid.Parse(of.Groups["chat"].Value) : Guid.Empty;
            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == chatId && m.UserId == subscription.UserId && m.LeftAt == null, ct))
            {
                return false;
            }
        }

        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            value = new[]
            {
                new
                {
                    subscriptionId = subscription.Id, changeType = item.ChangeType, clientState = subscription.ClientState,
                    subscriptionExpirationDateTime = subscription.ExpiresAt, resource = item.Resource,
                    resourceData = new { id = item.MessageId }, tenantId = tenant,
                },
            },
        }, JsonSerializerOptions.Web);
        await sender.PostAsync(subscription.NotificationUrl, "application/json", body, null, TimeSpan.FromSeconds(10), ct);
        return true;
    }

    private async Task<bool> MayReadAsync(ChangeSubscription subscription, CancellationToken ct)
    {
        if (subscription.ConversationId is { } chat)
        {
            return await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == subscription.UserId && m.LeftAt == null, ct);
        }

        try
        {
            await channels.RequireChannelAsync(subscription.TeamId!.Value, subscription.ChannelId!.Value, write: false, ct);
            return true;
        }
        catch (AppException)
        {
            return false;
        }
    }

    private async Task RemoveAsync(Guid id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var subscription = await db.ChangeSubscriptions.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == id && s.DeletedAt == null, ct);
        if (subscription is null)
        {
            return;
        }

        subscription.DeletedAt = now;
        ChangeSubscriptionRules.QueueLifecycle(db, subscription, ChangeSubscriptionRules.Removed, now);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Graph's lifecycle shape: <c>{"value":[{subscriptionId, subscriptionExpirationDateTime, tenantId, clientState,
    /// lifecycleEvent}]}</c> — "A lifecycle notification doesn't contain any information about a specific resource".</summary>
    private async Task<bool> DeliverLifecycleAsync(ChangeNotification item, string lifecycleEvent, CancellationToken ct)
    {
        var subscription = await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.Id == item.SubscriptionId, ct);
        // A removal is told after the subscription is gone; a challenge only while it lives.
        if (subscription?.LifecycleNotificationUrl is not { } url
            || (lifecycleEvent == ChangeSubscriptionRules.Reauthorize && (subscription.DeletedAt is not null || subscription.ExpiresAt <= clock.GetUtcNow())))
        {
            return false;
        }

        // No person is acted as here (a removal outlives the person's rights), so the tenant is read without the tenant filter.
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            value = new[]
            {
                new
                {
                    subscriptionId = subscription.Id, subscriptionExpirationDateTime = subscription.ExpiresAt, tenantId = tenant,
                    clientState = subscription.ClientState, lifecycleEvent,
                },
            },
        }, JsonSerializerOptions.Web);
        await sender.PostAsync(url, "application/json", body, null, TimeSpan.FromSeconds(10), ct);
        return true;
    }

    /// <summary>Queues reauthorizationRequired for subscriptions with a lifecycle address in their last hour, at most every 15 minutes.</summary>
    public async Task ChallengeAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var soon = now + ChangeSubscriptionRules.ChallengeWithin;
        var quiet = now - ChangeSubscriptionRules.ChallengeEvery;
        var due = await db.ChangeSubscriptions.IgnoreQueryFilters()
            .Where(s => s.DeletedAt == null && s.LifecycleNotificationUrl != null && s.ExpiresAt > now && s.ExpiresAt <= soon
                && (s.ChallengedAt == null || s.ChallengedAt <= quiet))
            .OrderBy(s => s.ExpiresAt).Take(100).ToListAsync(ct);
        foreach (var subscription in due)
        {
            subscription.ChallengedAt = now;
            ChangeSubscriptionRules.QueueLifecycle(db, subscription, ChangeSubscriptionRules.Reauthorize, now);
        }

        if (due.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }
    }
}

/// <summary>Delivers change notifications as they come (woken by the listener; looks every 5 seconds too).</summary>
public sealed class ChangeNotificationWorker(IServiceScopeFactory scopes, ChangeNotificationSignal signal, ILogger<ChangeNotificationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                bool more;
                await using (var challenges = scopes.CreateAsyncScope())
                {
                    await challenges.ServiceProvider.GetRequiredService<ChangeNotificationDispatch>().ChallengeAsync(stoppingToken);
                }

                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    more = await scope.ServiceProvider.GetRequiredService<ChangeNotificationDispatch>().RunOneAsync(stoppingToken);
                }
                while (more);

                await signal.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Change notification pass failed");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
