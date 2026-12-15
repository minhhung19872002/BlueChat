using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BlueChat.Application.Features.Chat;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Application.Features.Presence;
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
    DateTimeOffset ExpirationDateTime, string ApplicationId, string? LifecycleNotificationUrl = null, bool IncludeResourceData = false,
    string? EncryptionCertificateId = null);

/// <summary>Graph's rich notifications: <c>includeResourceData</c> with the application's certificate (base64 X.509, public key only) and its
/// own name for it. Sent together; on renewal both replace the stored ones (key rotation).</summary>
public sealed record ResourceDataRequest(bool IncludeResourceData, string? EncryptionCertificate, string? EncryptionCertificateId);

/// <summary>Which resources the caller's token may subscribe to (D89): chats by chat.read/write, channels by channel.messages.read. For an
/// organisation's application acting as itself (<c>App</c>), the organisation's chats by Chat.Messages.Read.All and its channels by
/// Channel.Messages.Read.All.</summary>
public sealed record SubscriptionRights(string ClientId, bool Chats, bool Channels, bool App = false, bool Teams = false, bool Presence = false,
    bool Recordings = false);

/// <summary>
/// Subscribes an application, for the signed-in person, to messages created, updated or deleted in one chat or channel (T-215, D90),
/// as Microsoft Graph does for chatMessage: the address is first checked with a validation token it must echo within 10 seconds.
/// </summary>
public sealed record CreateChangeSubscription(string Resource, string ChangeType, string NotificationUrl, string? ClientState,
    DateTimeOffset ExpirationDateTime, SubscriptionRights Rights, string? LifecycleNotificationUrl = null, ResourceDataRequest? ResourceData = null)
    : IRequest<ChangeSubscriptionDto>;

public sealed record GetChangeSubscriptions(SubscriptionRights Rights) : IRequest<IReadOnlyList<ChangeSubscriptionDto>>;

/// <summary>Moves the expiry; with a certificate and its id, also replaces the encryption certificate (Graph rotates keys by PATCH).</summary>
public sealed record RenewChangeSubscription(Guid Id, DateTimeOffset ExpirationDateTime, SubscriptionRights Rights, string? EncryptionCertificate = null,
    string? EncryptionCertificateId = null) : IRequest<ChangeSubscriptionDto>;

public sealed record DeleteChangeSubscription(Guid Id, SubscriptionRights Rights) : IRequest;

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

    internal static TimeSpan Longest(ChangeSubscription s) =>
        s.MeetingCalls ? MaxLifetimeWithLifecycle
        : s.PresenceOf is not null || s.LifecycleNotificationUrl is null ? MaxLifetime : MaxLifetimeWithLifecycle;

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

    /// <summary>Organisation-wide, application permissions only (Graph subscription-post-subscriptions, updated 2026-12-11, read
    /// 2026-12-13): /chats/getAllMessages with Chat.Read.All, /teams/getAllMessages with ChannelMessage.Read.All; delegated "Not
    /// supported"; no query options documented for them.</summary>
    [GeneratedRegex("^/chats/getAllMessages$")]
    public static partial Regex TenantChats();

    [GeneratedRegex("^/teams/getAllMessages$")]
    public static partial Regex TenantChannels();

    /// <summary>
    /// Chat membership (Graph "Get change notifications for chat membership", learn.microsoft.com/graph/teams-changenotifications-chatmembership,
    /// updated 2026-04-03, read 2026-12-13): <c>/chats/{id}/members</c> (delegated Chat.Read) and <c>/chats/getAllMembers</c> (application
    /// only, Chat.Read.All among others); "changes (create and delete)" — a person added or removed; resource data may be included.
    /// </summary>
    [GeneratedRegex("^/chats/(?<chat>[0-9a-fA-F-]{36})/members$")]
    public static partial Regex ChatMembers();

    [GeneratedRegex("^/chats/getAllMembers$")]
    public static partial Regex TenantChatMembers();

    /// <summary>
    /// Team membership (Graph "Get change notifications for membership changes in teams", learn.microsoft.com/graph/teams-changenotifications-teammembership,
    /// updated 2025-08-06, read 2026-12-13): <c>/teams/{id}/members</c> (delegated TeamMember.Read.All) and <c>/teams/getAllMembers</c>
    /// (application only); a member "added, removed, or updated" (created, deleted, updated — a role change); resource data may be included.
    /// </summary>
    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/members$")]
    public static partial Regex TeamMembers();

    [GeneratedRegex("^/teams/getAllMembers$")]
    public static partial Regex TenantTeamMembers();

    /// <summary>
    /// Channels themselves (Graph "Get change notifications for teams and channels", learn.microsoft.com/graph/teams-changenotifications-team-and-channel,
    /// updated 2025-08-06, read 2026-12-13): <c>/teams/{id}/channels</c> (delegated Channel.ReadBasic.All; "only the authorized users will
    /// receive notifications for private/shared channels") and <c>/teams/getAllChannels</c> (application only); created, updated, deleted;
    /// resource data "similar to that returned by GET".
    /// </summary>
    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels$")]
    public static partial Regex TeamChannels();

    [GeneratedRegex("^/teams/getAllChannels$")]
    public static partial Regex TenantTeamChannels();

    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/(?<channel>[0-9a-fA-F-]{36})$")]
    internal static partial Regex ChannelResource();

    /// <summary>
    /// Members of private and shared channels (Graph "Get change notifications for membership changes in channels",
    /// learn.microsoft.com/graph/teams-changenotifications-channelmembership, updated 2026-04-03, read 2026-12-13): <c>/teams/{id}/channels/getAllMembers</c>
    /// (delegated ChannelMember.Read.All) and <c>/teams/getAllChannels/getAllMembers</c> (application only); created, updated, deleted.
    /// A subscription of this kind has both <see cref="ChangeSubscription.Members"/> and <see cref="ChangeSubscription.ChannelObjects"/>.
    /// </summary>
    /// <summary>The teams a shared channel is shared with (the same Graph page): <c>/teams/{id}/channels/{id}/sharedWithTeams</c>, delegated or
    /// application; created when shared, deleted when no longer.</summary>
    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/(?<channel>[0-9a-fA-F-]{36})/sharedWithTeams$")]
    public static partial Regex SharedWithTeams();

    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/(?<channel>[0-9a-fA-F-]{36})/sharedWithTeams/(?<shared>[0-9a-fA-F-]{36})$")]
    internal static partial Regex SharedWithTeamResource();

    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/getAllMembers$")]
    public static partial Regex TeamChannelMembers();

    [GeneratedRegex("^/teams/getAllChannels/getAllMembers$")]
    public static partial Regex TenantChannelMembers();

    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})/channels/(?<channel>[0-9a-fA-F-]{36})/members/(?<user>[0-9a-fA-F-]{36})$")]
    internal static partial Regex ChannelMemberResource();

    /// <summary>Teams themselves (the same Graph page): <c>/teams/{id}</c> (delegated Team.ReadBasic.All) and <c>/teams</c> (application only).</summary>
    [GeneratedRegex("^/teams/(?<team>[0-9a-fA-F-]{36})$")]
    public static partial Regex OneTeam();

    [GeneratedRegex("^/teams$")]
    public static partial Regex AllTeams();

    /// <summary>
    /// Chats themselves (Graph "Get change notifications for chats", learn.microsoft.com/graph/teams-changenotifications-chat, updated
    /// 2026-04-03, read 2026-12-13): <c>/chats</c> (application only), <c>/chats/{id}</c> and <c>/users/{id}/chats</c> (delegated
    /// Chat.ReadBasic); "create and update"; resource data that "conforms to the chats schema".
    /// </summary>
    [GeneratedRegex("^/chats$")]
    public static partial Regex AllChatObjects();

    /// <summary>"supported only for chat subscriptions in user context": the payload gains <c>viewpoint</c> (isHidden, lastMessageReadDateTime).</summary>
    public const string UserSpecificQuery = "notifyOnUserSpecificProperties=true";

    [GeneratedRegex("^/chats/(?<chat>[0-9a-fA-F-]{36})$")]
    public static partial Regex OneChat();

    [GeneratedRegex("^/users/(?<user>[0-9a-fA-F-]{36})/chats$")]
    public static partial Regex UserChatObjects();

    /// <summary>
    /// Recordings (Graph "Get change notifications for transcripts and recordings", learn.microsoft.com/graph/teams-changenotifications-callrecording-and-calltranscript,
    /// updated 2026-06-29, read 2026-12-13): <c>/communications/onlineMeetings/getAllRecordings</c> and <c>/communications/adhocCalls/getAllRecordings</c>
    /// (application only), <c>/communications/onlineMeetings/{id}/recordings</c>, <c>/users/{id}/onlineMeetings/getAllRecordings</c> and
    /// <c>/users/{id}/adhocCalls/getAllRecordings</c> (delegated or application); "created" when a recording is ready. Transcripts are out of scope (T-301).
    /// </summary>
    [GeneratedRegex("^/(?:users/(?<user>[0-9a-fA-F-]{36})|communications)/(?<kind>onlineMeetings|adhocCalls)/getAllRecordings$")]
    public static partial Regex AllRecordings();

    [GeneratedRegex("^/communications/onlineMeetings/(?<meeting>[0-9a-fA-F-]{36})/recordings$")]
    public static partial Regex MeetingRecordings();

    [GeneratedRegex("^/users/[0-9a-fA-F-]{36}/(?:onlineMeetings|adhocCalls)/[0-9a-fA-F-]{36}/recordings/(?<recording>[0-9a-fA-F-]{36})$")]
    internal static partial Regex RecordingResource();

    /// <summary>
    /// A meeting's call events (Graph "Get change notifications for Microsoft Teams meeting call updates", learn.microsoft.com/graph/
    /// changenotifications-for-onlinemeeting, updated 2026-03-04, read 2026-12-13): <c>communications/onlineMeetings(joinWebUrl='{joinWebUrl}')/meetingCallEvents</c>,
    /// "where the joinWebUrl is the URL-encoded value of the meeting join URL"; application permissions only (OnlineMeetings.Read.All, here
    /// Meetings.ReadWrite.All); "updated" with eventType callStarted, callEnded or rosterUpdated ("when a participant joins and exits the call
    /// or lobby"); "A subscription has a maximum expiry period of three days."
    /// </summary>
    [GeneratedRegex("^/?communications/onlineMeetings\\(joinWebUrl='(?<url>[^']{1,300})'\\)/meetingCallEvents$")]
    public static partial Regex MeetingCallEvents();

    /// <summary>The meeting's join code in its join URL (<c>…/meet/{code}</c>), the URL encoded once or twice.</summary>
    public static string? JoinCodeOf(string encodedUrl)
    {
        var url = encodedUrl;
        for (var i = 0; i < 3 && url.Contains('%', StringComparison.Ordinal); i++)
        {
            url = Uri.UnescapeDataString(url);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/');
        return segments is [.., "meet", var code] && code.Length is > 0 and <= 64 ? code : null;
    }

    /// <summary>
    /// Presence (Graph "Get change notifications for presence", learn.microsoft.com/graph/changenotifications-for-presence, updated
    /// 2026-08-15, read 2026-12-13): <c>/communications/presences/{id}</c> or <c>/communications/presences?$filter=id in ('…','…')</c>
    /// ("maximum 650 user IDs"); delegated Presence.Read.All only ("Application: Not supported"); "Updated" only; "a maximum expiration
    /// time of an hour"; one presence subscription per person and application. Notified "when the user's Availability and Activity changes".
    /// </summary>
    [GeneratedRegex("^/communications/presences/(?<user>[0-9a-fA-F-]{36})$")]
    public static partial Regex OnePresence();

    [GeneratedRegex(@"^id\s+in\s*\((?<ids>[^()]*)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex PresenceFilter();

    public const int MaxPresenceIds = 650;

    /// <summary>The people a presence resource names, or null when it is not one (or not a valid one).</summary>
    public static IReadOnlyList<Guid>? PresenceIds(string resource)
    {
        if (OnePresence().Match(resource) is { Success: true } one)
        {
            return [Guid.Parse(one.Groups["user"].Value)];
        }

        const string prefix = "/communications/presences?$filter=";
        if (!resource.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var filter = PresenceFilter().Match(Uri.UnescapeDataString(resource[prefix.Length..].Replace('+', ' ')).Trim());
        if (!filter.Success)
        {
            return null;
        }

        var ids = new List<Guid>();
        foreach (var part in filter.Groups["ids"].Value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.Length < 3 || part[0] != '\'' || part[^1] != '\'' || !Guid.TryParse(part[1..^1], out var id))
            {
                return null;
            }

            if (!ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return ids.Count is > 0 and <= MaxPresenceIds ? ids : null;
    }

    /// <summary>The right a subscription needs, now and at each reauthorisation.</summary>
    internal static bool Allowed(ChangeSubscription s, SubscriptionRights rights) =>
        s.MeetingCalls ? rights.App && rights.Recordings
        : s.Recordings ? rights.Recordings
        : s.SharedWithTeams ? rights.Teams
        : s.PresenceOf is not null ? rights.Presence
        : (s.Members || s.ChannelObjects || s.TeamObjects) && s.ConversationId is null && !s.AllChats ? rights.Teams
        : s.AllChats || s.ConversationId is not null ? rights.Chats
        : rights.Channels;

    /// <summary>The caller's own subscriptions: the person's with this application, or the application's own organisation-wide ones.</summary>
    internal static IQueryable<ChangeSubscription> Owned(IQueryable<ChangeSubscription> query, SubscriptionRights rights, ICurrentUser currentUser)
    {
        if (rights.App)
        {
            return query.Where(s => s.UserId == null && s.ClientId == rights.ClientId);
        }

        var person = currentUser.UserId;
        return query.Where(s => s.UserId == person && s.ClientId == rights.ClientId);
    }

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
        if (query == UserSpecificQuery && (OneChat().IsMatch(path) || UserChatObjects().IsMatch(path)))
        {
            return (path, null, null);
        }

        var eq = query.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0 || query.Contains('&', StringComparison.Ordinal))
        {
            return null;
        }

        if (TenantChats().IsMatch(path) || TenantChannels().IsMatch(path) || ChatMembers().IsMatch(path) || TenantChatMembers().IsMatch(path)
            || TeamMembers().IsMatch(path) || TenantTeamMembers().IsMatch(path) || TeamChannels().IsMatch(path) || TenantTeamChannels().IsMatch(path)
            || OneTeam().IsMatch(path) || AllTeams().IsMatch(path) || TeamChannelMembers().IsMatch(path) || TenantChannelMembers().IsMatch(path)
            || AllChatObjects().IsMatch(path) || OneChat().IsMatch(path) || UserChatObjects().IsMatch(path) || AllRecordings().IsMatch(path)
            || MeetingRecordings().IsMatch(path) || SharedWithTeams().IsMatch(path))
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
        new(s.Id, s.Resource, s.ChangeTypes, s.NotificationUrl, s.ClientState, s.ExpiresAt, s.ClientId, s.LifecycleNotificationUrl,
            s.IncludeResourceData, s.EncryptionCertificateId);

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
        RuleFor(r => r.Resource).NotEmpty().MaximumLength(30000).Must(r => ChangeSubscriptionRules.PresenceIds(r) is not null
            || ChangeSubscriptionRules.MeetingCallEvents().IsMatch(r)
            || (r.Length <= 300 && ChangeSubscriptionRules.Split(r) is { } split
                && (ChangeSubscriptionRules.Chat().IsMatch(split.Path) || ChangeSubscriptionRules.Channel().IsMatch(split.Path)
                    || ChangeSubscriptionRules.UserChats().IsMatch(split.Path) || ChangeSubscriptionRules.TenantChats().IsMatch(split.Path)
                    || ChangeSubscriptionRules.TenantChannels().IsMatch(split.Path) || ChangeSubscriptionRules.ChatMembers().IsMatch(split.Path)
                    || ChangeSubscriptionRules.TenantChatMembers().IsMatch(split.Path) || ChangeSubscriptionRules.TeamMembers().IsMatch(split.Path)
                    || ChangeSubscriptionRules.TenantTeamMembers().IsMatch(split.Path) || ChangeSubscriptionRules.TeamChannels().IsMatch(split.Path)
                    || ChangeSubscriptionRules.TenantTeamChannels().IsMatch(split.Path) || ChangeSubscriptionRules.OneTeam().IsMatch(split.Path)
                    || ChangeSubscriptionRules.AllTeams().IsMatch(split.Path) || ChangeSubscriptionRules.TeamChannelMembers().IsMatch(split.Path)
                    || ChangeSubscriptionRules.TenantChannelMembers().IsMatch(split.Path) || ChangeSubscriptionRules.AllChatObjects().IsMatch(split.Path)
                    || ChangeSubscriptionRules.OneChat().IsMatch(split.Path) || ChangeSubscriptionRules.UserChatObjects().IsMatch(split.Path)
                    || ChangeSubscriptionRules.AllRecordings().IsMatch(split.Path) || ChangeSubscriptionRules.MeetingRecordings().IsMatch(split.Path)
                    || ChangeSubscriptionRules.SharedWithTeams().IsMatch(split.Path))))
            .WithErrorCode("subscription_resource_invalid");
        RuleFor(r => r.ChangeType).NotEmpty().Must(ChangeSubscriptionRules.IsChangeType).WithErrorCode("subscription_change_type_invalid");
        RuleFor(r => r.NotificationUrl).NotEmpty().Must(url => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"
            && url.Length <= 2048).WithErrorCode("subscription_url_invalid");
        RuleFor(r => r.LifecycleNotificationUrl).Must(url => url is null || (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"
            && url.Length <= 2048)).WithErrorCode("subscription_url_invalid");
        RuleFor(r => r.ClientState).MaximumLength(128);
    }
}

/// <summary>
/// Encrypts a notification's resource data as Microsoft Graph does ("Set up change notifications that include resource data",
/// learn.microsoft.com/graph/change-notifications-with-resource-data, updated 2026-04-17, read 2026-12-13): a single-use symmetric key per
/// item; the data with AES-CBC, PKCS7 padding, the IV being "the first 16 bytes of the symmetric key"; the key with the certificate's RSA public
/// key and OAEP (SHA-1, as Graph's own C# and Java samples decrypt it); <c>dataSignature</c> = HMAC-SHA256 of the encrypted data under the
/// symmetric key. All base64. The certificate is RSA, 2,048 to 4,096 bits; its issuer is not checked ("doesn't verify the certificate issuer").
/// </summary>
public static class ResourceDataEncryption
{
    /// <summary>A readable certificate with its id, or <c>subscription_certificate_invalid</c>.</summary>
    public static void Require(string? certificate, string? certificateId)
    {
        using var loaded = Load(certificate);
        if (loaded is null || certificateId is not { Length: > 0 and <= 128 })
        {
            throw AppException.BadRequest("subscription_certificate_invalid");
        }
    }

    public static X509Certificate2? Load(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > 8192)
        {
            return null;
        }

        try
        {
            var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(base64.Trim()));
            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is { KeySize: >= 2048 and <= 4096 })
            {
                return certificate;
            }

            certificate.Dispose();
            return null;
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Graph's <c>encryptedContent</c>: data, dataSignature, dataKey, encryptionCertificateId, encryptionCertificateThumbprint.</summary>
    public static object Encrypt(byte[] content, string certificateBase64, string certificateId)
    {
        using var certificate = Load(certificateBase64) ?? throw new InvalidOperationException("the subscription's certificate cannot be read");
        using var rsa = certificate.GetRSAPublicKey()!;
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            var data = aes.EncryptCbc(content, key.AsSpan(0, 16), PaddingMode.PKCS7);
            return new
            {
                data = Convert.ToBase64String(data),
                dataSignature = Convert.ToBase64String(HMACSHA256.HashData(key, data)),
                dataKey = Convert.ToBase64String(rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA1)),
                encryptionCertificateId = certificateId,
                encryptionCertificateThumbprint = certificate.Thumbprint,
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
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
    BlueChat.Infrastructure.Presence.PresenceStore presence, TimeProvider clock) : IRequestHandler<CreateChangeSubscription, ChangeSubscriptionDto>
{
    public async Task<ChangeSubscriptionDto> Handle(CreateChangeSubscription request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var watched = ChangeSubscriptionRules.PresenceIds(request.Resource);
        var callEvents = ChangeSubscriptionRules.MeetingCallEvents().Match(request.Resource);
        var (path, search, mentioned) = watched is null && !callEvents.Success ? ChangeSubscriptionRules.Split(request.Resource)!.Value : (request.Resource, null, null);
        var subscription = new ChangeSubscription
        {
            PresenceOf = watched is null ? null : string.Join(',', watched),
            Search = search, MentionedUserId = mentioned,
            ClientId = request.Rights.ClientId, Resource = request.Resource,
            ChangeTypes = ChangeSubscriptionRules.Normalise(request.ChangeType), NotificationUrl = request.NotificationUrl,
            ClientState = request.ClientState, ExpiresAt = request.ExpirationDateTime, LifecycleNotificationUrl = request.LifecycleNotificationUrl,
        };
        if (request.ResourceData is { IncludeResourceData: true } data)
        {
            ResourceDataEncryption.Require(data.EncryptionCertificate, data.EncryptionCertificateId);
            subscription.IncludeResourceData = true;
            subscription.EncryptionCertificate = data.EncryptionCertificate!.Trim();
            subscription.EncryptionCertificateId = data.EncryptionCertificateId;
        }

        if (request.ExpirationDateTime <= now || request.ExpirationDateTime > now + ChangeSubscriptionRules.Longest(subscription))
        {
            throw AppException.BadRequest("subscription_expiration_invalid");
        }

        var tenantMembers = ChangeSubscriptionRules.TenantChatMembers().IsMatch(path);
        var tenantTeamMembers = ChangeSubscriptionRules.TenantTeamMembers().IsMatch(path);
        var tenantChannelMembers = ChangeSubscriptionRules.TenantChannelMembers().IsMatch(path);
        var channelMembers = ChangeSubscriptionRules.TeamChannelMembers().Match(path);
        var allTeams = ChangeSubscriptionRules.AllTeams().IsMatch(path);
        var oneTeam = channelMembers.Success ? channelMembers : ChangeSubscriptionRules.OneTeam().Match(path);
        subscription.TeamObjects = allTeams || (oneTeam.Success && !channelMembers.Success);
        var tenantTeamChannels = ChangeSubscriptionRules.TenantTeamChannels().IsMatch(path) || allTeams || tenantChannelMembers;
        var teamChannels = oneTeam.Success ? oneTeam : ChangeSubscriptionRules.TeamChannels().Match(path);
        subscription.ChannelObjects = !subscription.TeamObjects && (tenantTeamChannels || teamChannels.Success);
        var ofChannels = tenantChannelMembers || channelMembers.Success;
        var teamMembers = teamChannels.Success ? teamChannels : ChangeSubscriptionRules.TeamMembers().Match(path);
        subscription.Members = tenantMembers || tenantTeamMembers || ofChannels || (teamMembers.Success && !teamChannels.Success)
            || ChangeSubscriptionRules.ChatMembers().IsMatch(path);
        var allChatObjects = ChangeSubscriptionRules.AllChatObjects().IsMatch(path);
        subscription.ChatObjects = allChatObjects || ChangeSubscriptionRules.OneChat().IsMatch(path) || ChangeSubscriptionRules.UserChatObjects().IsMatch(path);
        subscription.UserSpecific = subscription.ChatObjects && request.Resource.EndsWith("?" + ChangeSubscriptionRules.UserSpecificQuery, StringComparison.Ordinal);
        var tenantChats = tenantMembers || allChatObjects || ChangeSubscriptionRules.TenantChats().IsMatch(path);
        var allRecordings = ChangeSubscriptionRules.AllRecordings().Match(path);
        var meetingRecordings = ChangeSubscriptionRules.MeetingRecordings().Match(path);
        if (callEvents.Success)
        {
            await MeetingCallsAsync(subscription, callEvents, request.Rights, now, ct);
        }
        else if (allRecordings.Success || meetingRecordings.Success)
        {
            await RecordingsAsync(subscription, allRecordings, meetingRecordings, request.Rights, now, ct);
        }
        else if (ChangeSubscriptionRules.SharedWithTeams().Match(path) is { Success: true } shared)
        {
            await SharedWithTeamsAsync(subscription, shared, request.Rights, now, ct);
        }
        else if (tenantChats || tenantTeamMembers || tenantTeamChannels || ChangeSubscriptionRules.TenantChannels().IsMatch(path))
        {
            // Application permissions only: a person's token cannot reach the whole organisation. /teams/getAllMembers is every team's
            // members (AllChannels with Members).
            (subscription.AllChats, subscription.AllChannels) = (tenantChats, !tenantChats);
            if (!request.Rights.App || !ChangeSubscriptionRules.Allowed(subscription, request.Rights))
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            // "Duplicate subscriptions aren't allowed": the same resource and change types return 409.
            if (await db.ChangeSubscriptions.AnyAsync(s => s.UserId == null && s.ClientId == subscription.ClientId && s.Resource == subscription.Resource
                    && s.ChangeTypes == subscription.ChangeTypes && s.ExpiresAt > now, ct))
            {
                throw new AppException(409, "subscription_duplicate");
            }
        }
        else if (request.Rights.App)
        {
            throw AppException.Forbidden("insufficient_scope");
        }
        else if (watched is not null)
        {
            if (!request.Rights.Presence)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            if (subscription.ChangeTypes != "updated")
            {
                throw AppException.BadRequest("subscription_change_type_invalid");
            }

            if (await db.Users.CountAsync(u => watched.Contains(u.Id) && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null, ct)
                != watched.Count)
            {
                throw AppException.NotFound("user_not_found");
            }

            if (await db.ChangeSubscriptions.AnyAsync(s => s.UserId == currentUser.UserId && s.ClientId == subscription.ClientId && s.PresenceOf != null
                    && s.ExpiresAt > now, ct))
            {
                throw new AppException(409, "subscription_duplicate");
            }

            // What everyone shows now: only what changes after this is told.
            subscription.PresenceSeen = JsonSerializer.Serialize(await PresenceGraph.SnapshotAsync(db, presence, currentUser.TenantId, watched, now, ct));
        }
        else if (teamMembers.Success)
        {
            if (!request.Rights.Teams)
            {
                throw AppException.Forbidden("insufficient_scope");
            }

            var team = Guid.Parse(teamMembers.Groups["team"].Value);
            if (!await db.TeamMembers.AnyAsync(m => m.TeamId == team && m.UserId == currentUser.UserId, ct))
            {
                throw AppException.NotFound("team_not_found");
            }

            subscription.TeamId = team;
        }
        else if ((ChangeSubscriptionRules.UserChats().Match(path) is { Success: true } userMessages ? userMessages
                     : ChangeSubscriptionRules.UserChatObjects().Match(path)) is { Success: true } user)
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
        else if ((ChangeSubscriptionRules.Chat().Match(path) is { Success: true } messages ? messages
                     : ChangeSubscriptionRules.ChatMembers().Match(path) is { Success: true } members ? members
                     : ChangeSubscriptionRules.OneChat().Match(path)) is { Success: true } chat)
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

        if (!request.Rights.App)
        {
            subscription.UserId = currentUser.UserId;
        }

        // 25 live ones per person (any application), or per application for its organisation-wide ones.
        var live = request.Rights.App
            ? db.ChangeSubscriptions.Where(s => s.UserId == null && s.ClientId == request.Rights.ClientId)
            : db.ChangeSubscriptions.Where(s => s.UserId == subscription.UserId);
        if (await live.CountAsync(s => s.ExpiresAt > now, ct) >= ChangeSubscriptionRules.MaxPerPerson)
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

    /// <summary>A shared channel's teams: for someone who may read the channel, or the organisation's application.</summary>
    private async Task SharedWithTeamsAsync(ChangeSubscription subscription, System.Text.RegularExpressions.Match shared, SubscriptionRights rights,
        DateTimeOffset now, CancellationToken ct)
    {
        subscription.SharedWithTeams = true;
        if (!rights.Teams)
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        var (team, channel) = (Guid.Parse(shared.Groups["team"].Value), Guid.Parse(shared.Groups["channel"].Value));
        if (!rights.App)
        {
            await channels.RequireChannelAsync(team, channel, write: false, ct);
        }

        if (!await db.Channels.AnyAsync(c => c.Id == channel && c.TeamId == team && c.Type == ChannelType.Shared, ct))
        {
            throw AppException.NotFound("channel_not_found");
        }

        (subscription.TeamId, subscription.ChannelId) = (team, channel);
        if (rights.App && await db.ChangeSubscriptions.AnyAsync(s => s.UserId == null && s.ClientId == subscription.ClientId
                && s.Resource == subscription.Resource && s.ChangeTypes == subscription.ChangeTypes && s.ExpiresAt > now, ct))
        {
            throw new AppException(409, "subscription_duplicate");
        }
    }

    /// <summary>A meeting's call events, for the organisation's application only; the meeting is found by its join URL.</summary>
    private async Task MeetingCallsAsync(ChangeSubscription subscription, System.Text.RegularExpressions.Match match, SubscriptionRights rights,
        DateTimeOffset now, CancellationToken ct)
    {
        subscription.MeetingCalls = true;
        if (!ChangeSubscriptionRules.Allowed(subscription, rights))
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        if (subscription.ChangeTypes != "updated")
        {
            throw AppException.BadRequest("subscription_change_type_invalid");
        }

        var code = ChangeSubscriptionRules.JoinCodeOf(match.Groups["url"].Value) ?? throw AppException.NotFound("meeting_not_found");
        subscription.MeetingId = await db.Meetings.AsNoTracking().Where(m => m.JoinCode == code).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("meeting_not_found");
        if (await db.ChangeSubscriptions.AnyAsync(s => s.UserId == null && s.ClientId == subscription.ClientId && s.MeetingCalls
                && s.MeetingId == subscription.MeetingId && s.ExpiresAt > now, ct))
        {
            throw new AppException(409, "subscription_duplicate");
        }
    }

    /// <summary>Recordings: the organisation's for its application; one meeting for someone who may read it; a person's own meetings
    /// (or calls) for them, anyone's for the application.</summary>
    private async Task RecordingsAsync(ChangeSubscription subscription, System.Text.RegularExpressions.Match all, System.Text.RegularExpressions.Match meeting,
        SubscriptionRights rights, DateTimeOffset now, CancellationToken ct)
    {
        subscription.Recordings = true;
        subscription.AdhocCalls = all.Success && all.Groups["kind"].Value == "adhocCalls";
        if (!rights.Recordings)
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        if (meeting.Success)
        {
            var id = Guid.Parse(meeting.Groups["meeting"].Value);
            var found = await db.Meetings.AsNoTracking().Where(m => m.Id == id).Select(m => new { m.OrganizerId, m.ConversationId }).FirstOrDefaultAsync(ct)
                ?? throw AppException.NotFound("meeting_not_found");
            if (!rights.App && found.OrganizerId != currentUser.UserId && !await db.ConversationMembers.AnyAsync(m => m.ConversationId == found.ConversationId
                    && m.UserId == currentUser.UserId && m.LeftAt == null, ct))
            {
                throw AppException.NotFound("meeting_not_found");
            }

            subscription.MeetingId = id;
        }
        else if (all.Groups["user"].Success)
        {
            var user = Guid.Parse(all.Groups["user"].Value);
            if (!rights.App && user != currentUser.UserId)
            {
                throw AppException.Forbidden("subscription_user_not_self");
            }

            if (!await db.Users.AnyAsync(u => u.Id == user && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null, ct))
            {
                throw AppException.NotFound("user_not_found");
            }

            subscription.OrganiserId = user;
        }
        else if (!rights.App)
        {
            // The whole organisation's: application permissions only.
            throw AppException.Forbidden("insufficient_scope");
        }

        if (rights.App && await db.ChangeSubscriptions.AnyAsync(s => s.UserId == null && s.ClientId == subscription.ClientId
                && s.Resource == subscription.Resource && s.ChangeTypes == subscription.ChangeTypes && s.ExpiresAt > now, ct))
        {
            throw new AppException(409, "subscription_duplicate");
        }
    }
}

public sealed class GetChangeSubscriptionsHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetChangeSubscriptions, IReadOnlyList<ChangeSubscriptionDto>>
{
    public async Task<IReadOnlyList<ChangeSubscriptionDto>> Handle(GetChangeSubscriptions request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return (await ChangeSubscriptionRules.Owned(db.ChangeSubscriptions.AsNoTracking(), request.Rights, currentUser)
                .Where(s => s.ExpiresAt > now).OrderBy(s => s.CreatedAt).ToListAsync(ct))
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
        var subscription = await ChangeSubscriptionRules.Owned(db.ChangeSubscriptions, request.Rights, currentUser)
                .FirstOrDefaultAsync(s => s.Id == request.Id && s.ExpiresAt > now, ct)
            ?? throw AppException.NotFound("subscription_not_found");
        if (request.ExpirationDateTime <= now || request.ExpirationDateTime > now + ChangeSubscriptionRules.Longest(subscription))
        {
            throw AppException.BadRequest("subscription_expiration_invalid");
        }

        subscription.ExpiresAt = request.ExpirationDateTime;
        if (request.EncryptionCertificate is { } certificate || request.EncryptionCertificateId is not null)
        {
            ResourceDataEncryption.Require(request.EncryptionCertificate, request.EncryptionCertificateId);
            if (!subscription.IncludeResourceData)
            {
                throw AppException.BadRequest("subscription_certificate_invalid");
            }

            (subscription.EncryptionCertificate, subscription.EncryptionCertificateId) = (request.EncryptionCertificate!.Trim(), request.EncryptionCertificateId);
        }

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
        var subscription = await ChangeSubscriptionRules.Owned(db.ChangeSubscriptions, request.Rights, currentUser)
                .FirstOrDefaultAsync(s => s.Id == request.Id && s.ExpiresAt > now, ct)
            ?? throw AppException.NotFound("subscription_not_found");
        if (!ChangeSubscriptionRules.Allowed(subscription, request.Rights))
        {
            // The application's role, or the person's scope, is checked again (its token was just validated).
            throw AppException.Forbidden("insufficient_scope");
        }

        // A person must still be where the subscription looks (the application's is organisation-wide; presence is anyone of it).
        if (subscription.UserId is not null && subscription.PresenceOf is null && !subscription.Recordings && !subscription.MeetingCalls)
        {
            if ((subscription.Members || subscription.ChannelObjects || subscription.TeamObjects) && subscription.TeamId is { } team)
            {
                if (!await db.TeamMembers.AnyAsync(m => m.TeamId == team && m.UserId == currentUser.UserId, ct))
                {
                    throw AppException.NotFound("team_not_found");
                }
            }
            else if (subscription.ConversationId is { } chat)
            {
                if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == currentUser.UserId && m.LeftAt == null, ct))
                {
                    throw AppException.NotFound("conversation_not_found");
                }
            }
            else if (!subscription.AllChats)
            {
                await channels.RequireChannelAsync(subscription.TeamId!.Value, subscription.ChannelId!.Value, write: false, ct);
            }
        }

        subscription.ChallengedAt = now;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class DeleteChangeSubscriptionHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<DeleteChangeSubscription>
{
    public async Task Handle(DeleteChangeSubscription request, CancellationToken ct)
    {
        var subscription = await ChangeSubscriptionRules.Owned(db.ChangeSubscriptions, request.Rights, currentUser)
                .FirstOrDefaultAsync(s => s.Id == request.Id, ct)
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
        if (chat && changeType == "created" && MembershipChange(message) is { } membership)
        {
            await MembersChangedAsync(message, membership.ChangeType, membership.People, now, ct);
        }

        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.ExpiresAt > now && !s.Members && !s.ChannelObjects && !s.TeamObjects && !s.ChatObjects && !s.Recordings && !s.MeetingCalls && !s.SharedWithTeams && s.PresenceOf == null && (s.ConversationId == message.ConversationId || (place.ChannelId != null && s.ChannelId == place.ChannelId)
                || (s.UserId == null && ((s.AllChats && chat) || (s.AllChannels && !chat)))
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

    /// <summary>A chat's system message about people joining (created) or leaving (deleted).</summary>
    private static (string ChangeType, IReadOnlyList<Guid> People)? MembershipChange(StoredMessage message) => message.Event switch
    {
        { Type: SystemEventTypes.MembersAdded or SystemEventTypes.MembersAutoAdded or SystemEventTypes.MemberJoinedByLink } e => ("created", e.UserIds),
        { Type: SystemEventTypes.MemberRemoved or SystemEventTypes.MembersAutoRemoved } e => ("deleted", e.UserIds),
        { Type: SystemEventTypes.MemberLeft } e => ("deleted", e.UserIds.Count > 0 ? e.UserIds : [e.ActorId]),
        _ => null,
    };

    private async Task MembersChangedAsync(StoredMessage message, string changeType, IReadOnlyList<Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        var subscriptions = await db.ChangeSubscriptions.AsNoTracking()
            .Where(s => s.ExpiresAt > now && s.Members && (s.ConversationId == message.ConversationId || (s.UserId == null && s.AllChats)))
            .Select(s => new { s.Id, s.ChangeTypes }).ToListAsync(ct);
        var wanted = subscriptions.Where(s => s.ChangeTypes.Split(',').Contains(changeType)).ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        db.ChangeNotifications.AddRange(wanted.SelectMany(s => people.Distinct().Select(person => new ChangeNotification
        {
            SubscriptionId = s.Id, ChangeType = changeType, Resource = $"/chats/{message.ConversationId}/members/{person}", MessageId = message.Id,
            MemberUserId = person, DueAt = now,
        })));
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
    BlueChat.Infrastructure.Presence.PresenceStore presence, TimeProvider clock, ILogger<ChangeNotificationDispatch> log)
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(4);
    private static readonly string[] OwnerRole = ["owner"];
    private static readonly string[] GuestRole = ["guest"];
    private static readonly string[] NoRole = [];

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

        if (subscription.UserId is null)
        {
            // The organisation's application: acts for no person; a suspended organisation gets nothing.
            if (await identity.ActForTenantAsync(subscription.TenantId, ct) != ResolveFailure.None)
            {
                return false;
            }
        }
        else if (await identity.ActAsAsync(subscription.TenantId, subscription.UserId.Value, ct) != ResolveFailure.None
            || (!subscription.AllChats && !await MayReadAsync(subscription, ct)))
        {
            // The person can no longer read the place (left, removed, account off): Graph removes such a subscription and says so.
            await RemoveAsync(subscription.Id, ct);
            return false;
        }

        // All the person's chats: a chat they have left since is skipped, the subscription stays.
        if (subscription.AllChats && subscription.UserId is not null)
        {
            var of = ChangeSubscriptionRules.ChatOfResource().Match(item.Resource) is { Success: true } inChat ? inChat
                : ChangeSubscriptionRules.OneChat().Match(item.Resource);
            var chatId = of.Success ? Guid.Parse(of.Groups["chat"].Value) : Guid.Empty;
            if (!await db.ConversationMembers.AnyAsync(m => m.ConversationId == chatId && m.UserId == subscription.UserId && m.LeftAt == null, ct))
            {
                return false;
            }
        }

        // A private or shared channel is told only to people in it (the application's organisation-wide subscription sees every channel).
        var channelResource = ChangeSubscriptionRules.ChannelResource().Match(item.Resource);
        if (channelResource.Success && subscription.UserId is { } reader)
        {
            var channelId = Guid.Parse(channelResource.Groups["channel"].Value);
            var type = await db.Channels.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == channelId && c.TenantId == subscription.TenantId)
                .Select(c => (ChannelType?)c.Type).FirstOrDefaultAsync(ct);
            if (type is null || (type != ChannelType.Standard && !await db.ChannelMembers.IgnoreQueryFilters()
                    .AnyAsync(m => m.ChannelId == channelId && m.UserId == reader && m.TenantId == subscription.TenantId, ct)))
            {
                return false;
            }
        }

        // Members of a private or shared channel: told only to people in it (or about themselves).
        var channelMember = ChangeSubscriptionRules.ChannelMemberResource().Match(item.Resource);
        if (channelMember.Success && subscription.UserId is { } inChannel)
        {
            var channelId = Guid.Parse(channelMember.Groups["channel"].Value);
            if (item.MemberUserId != inChannel && !await db.ChannelMembers.AnyAsync(m => m.ChannelId == channelId && m.UserId == inChannel, ct))
            {
                return false;
            }
        }

        // A recording: a person is told only of one they may watch (the call's people).
        var recordingResource = ChangeSubscriptionRules.RecordingResource().Match(item.Resource);
        if (recordingResource.Success && subscription.UserId is { } viewer)
        {
            var chat = await db.Recordings.AsNoTracking().Where(r => r.Id == item.MessageId).Select(r => (Guid?)r.ConversationId).FirstOrDefaultAsync(ct);
            if (chat is null || !await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == viewer && m.LeftAt == null, ct))
            {
                return false;
            }
        }

        object? encryptedContent = null;
        if (subscription.IncludeResourceData)
        {
            // The message as the person reads it now (as the API's GET gives it), never past their window of the chat.
            if (await (item.EventData is { } eventData ? Task.FromResult<byte[]?>(System.Text.Encoding.UTF8.GetBytes(eventData))
                    : subscription.PresenceOf is not null && item.MemberUserId is { } watchedPerson
                        ? PresenceJsonAsync(subscription, watchedPerson, ct)
                    : item.MemberUserId is { } member ? MemberJsonAsync(item, member, ct)
                    : channelResource.Success ? ChannelJsonAsync(subscription, item.MessageId, ct)
                    : ChangeSubscriptionRules.OneTeam().IsMatch(item.Resource) ? TeamJsonAsync(subscription, item.MessageId, ct)
                    : ChangeSubscriptionRules.OneChat().IsMatch(item.Resource) ? ChatJsonAsync(subscription, item.MessageId, ct)
                    : recordingResource.Success ? RecordingJsonAsync(subscription, item.MessageId, ct)
                    : ChangeSubscriptionRules.SharedWithTeamResource().Match(item.Resource) is { Success: true } sharedWith
                        ? SharedWithTeamJsonAsync(subscription, Guid.Parse(sharedWith.Groups["channel"].Value), item.MessageId, ct)
                    : MessageJsonAsync(subscription, item.MessageId, ct)) is not { } content)
            {
                return false;
            }

            encryptedContent = ResourceDataEncryption.Encrypt(content, subscription.EncryptionCertificate!, subscription.EncryptionCertificateId!);
        }

        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var notification = JsonSerializer.SerializeToNode(new
        {
            subscriptionId = subscription.Id, changeType = item.ChangeType, clientState = subscription.ClientState,
            subscriptionExpirationDateTime = subscription.ExpiresAt, resource = item.Resource,
            resourceData = new { id = item.MemberUserId ?? item.MessageId }, tenantId = tenant,
        }, JsonSerializerOptions.Web)!.AsObject();
        if (encryptedContent is not null)
        {
            notification["encryptedContent"] = JsonSerializer.SerializeToNode(encryptedContent, JsonSerializerOptions.Web);
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(new System.Text.Json.Nodes.JsonObject { ["value"] = new System.Text.Json.Nodes.JsonArray(notification) },
            JsonSerializerOptions.Web);
        await sender.PostAsync(subscription.NotificationUrl, "application/json", body, null, TimeSpan.FromSeconds(10), ct);
        return true;
    }

    /// <summary>The member as Graph's aadUserConversationMember gives it: id, userId, displayName, email, roles, visibleHistoryStartDateTime.
    /// Someone removed since is told with what is known of them.</summary>
    private async Task<byte[]?> MemberJsonAsync(ChangeNotification item, Guid userId, CancellationToken ct)
    {
        var placeId = Guid.Parse(item.Resource.Split('/')[2]);
        var person = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.DisplayName, u.Email }).FirstOrDefaultAsync(ct);
        if (ChangeSubscriptionRules.ChannelMemberResource().Match(item.Resource) is { Success: true } inChannel)
        {
            var channelId = Guid.Parse(inChannel.Groups["channel"].Value);
            var channelRole = await db.ChannelMembers.AsNoTracking().Where(m => m.ChannelId == channelId && m.UserId == userId)
                .Select(m => (ChannelMemberRole?)m.Role).FirstOrDefaultAsync(ct);
            return person is null ? null : JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = userId, userId, person.DisplayName, person.Email, roles = channelRole == ChannelMemberRole.Owner ? OwnerRole : NoRole,
            }, JsonSerializerOptions.Web);
        }

        if (item.Resource.StartsWith("/teams/", StringComparison.Ordinal))
        {
            var role = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == placeId && m.UserId == userId).Select(m => (TeamMemberRole?)m.Role)
                .FirstOrDefaultAsync(ct);
            return person is null ? null : JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = userId, userId, person.DisplayName, person.Email,
                roles = role switch { TeamMemberRole.Owner => OwnerRole, TeamMemberRole.Guest => GuestRole, _ => NoRole },
            }, JsonSerializerOptions.Web);
        }

        var chatId = placeId;
        var member = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == chatId && m.UserId == userId)
            .OrderByDescending(m => m.JoinedAt).Select(m => new { m.Role, m.JoinedAt, m.HistoryFromSequence }).FirstOrDefaultAsync(ct);
        if (person is null)
        {
            return null;
        }

        DateTimeOffset? historyFrom = null;
        if (member is { HistoryFromSequence: > 1 })
        {
            historyFrom = await db.Messages.AsNoTracking().Where(m => m.ConversationId == chatId && m.Sequence >= member.HistoryFromSequence)
                .OrderBy(m => m.Sequence).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct) ?? member.JoinedAt;
        }

        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = userId, userId, person.DisplayName, person.Email,
            roles = member?.Role switch { ConversationMemberRole.Owner => OwnerRole, ConversationMemberRole.Guest => GuestRole, _ => NoRole },
            visibleHistoryStartDateTime = historyFrom ?? DateTimeOffset.MinValue,
        }, JsonSerializerOptions.Web);
    }

    /// <summary>The channel as Graph's channel resource gives it: id, createdDateTime, displayName, description, membershipType.</summary>
    private async Task<byte[]?> ChannelJsonAsync(ChangeSubscription subscription, Guid channelId, CancellationToken ct)
    {
        var channel = await db.Channels.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == channelId && c.TenantId == subscription.TenantId)
            .Select(c => new { c.Id, c.CreatedAt, c.Name, c.Description, c.Type }).FirstOrDefaultAsync(ct);
        return channel is null ? null : JsonSerializer.SerializeToUtf8Bytes(new
        {
            channel.Id, createdDateTime = channel.CreatedAt, displayName = channel.Name, channel.Description,
            membershipType = channel.Type switch { ChannelType.Private => "private", ChannelType.Shared => "shared", _ => "standard" },
        }, JsonSerializerOptions.Web);
    }

    /// <summary>The presence as Graph's presence resource gives it: id, availability, activity.</summary>
    private async Task<byte[]?> PresenceJsonAsync(ChangeSubscription subscription, Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var shown = (await PresenceGraph.SnapshotAsync(db, presence, subscription.TenantId, [userId], now, ct)).GetValueOrDefault(userId);
        if (shown is null)
        {
            return null;
        }

        var (availability, activity) = PresenceGraph.Parse(shown);
        return JsonSerializer.SerializeToUtf8Bytes(new { id = userId, availability, activity }, JsonSerializerOptions.Web);
    }

    /// <summary>The chat as Graph's chat resource gives it: id, topic, createdDateTime, lastUpdatedDateTime, chatType, tenantId.</summary>
    private async Task<byte[]?> ChatJsonAsync(ChangeSubscription subscription, Guid chatId, CancellationToken ct)
    {
        var chat = await db.Conversations.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == chatId && c.TenantId == subscription.TenantId)
            .Select(c => new { c.Id, c.Title, c.CreatedAt, c.UpdatedAt, c.Type }).FirstOrDefaultAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        if (chat is null)
        {
            return null;
        }

        var json = JsonSerializer.SerializeToNode(new
        {
            chat.Id, topic = chat.Title, createdDateTime = chat.CreatedAt, lastUpdatedDateTime = chat.UpdatedAt,
            chatType = chat.Type switch { ConversationType.OneOnOne => "oneOnOne", ConversationType.Meeting => "meeting", ConversationType.Self => "self", _ => "group" },
            tenantId = tenant,
        }, JsonSerializerOptions.Web)!.AsObject();
        if (subscription.UserSpecific && subscription.UserId is { } me)
        {
            // chatViewpoint: whether the person hid the chat, and the time of the last message they have read.
            var member = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == chatId && m.UserId == me)
                .Select(m => new { m.Hidden, m.LastReadSequence }).FirstOrDefaultAsync(ct);
            var readUpTo = member is null || member.LastReadSequence == 0 ? null : await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == chatId && m.Sequence <= member.LastReadSequence).OrderByDescending(m => m.Sequence)
                .Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct);
            json["viewpoint"] = JsonSerializer.SerializeToNode(new { isHidden = member?.Hidden ?? false, lastMessageReadDateTime = readUpTo },
                JsonSerializerOptions.Web);
        }

        return JsonSerializer.SerializeToUtf8Bytes(json, JsonSerializerOptions.Web);
    }

    /// <summary>The team as Graph's sharedWithChannelTeamInfo gives it: id, displayName, isHostTeam, tenantId.</summary>
    private async Task<byte[]?> SharedWithTeamJsonAsync(ChangeSubscription subscription, Guid channelId, Guid teamId, CancellationToken ct)
    {
        var inside = await db.ChannelShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.ChannelId == channelId && s.SharedWithTeamId == teamId && s.TenantId == subscription.TenantId)
            .Join(db.Teams.IgnoreQueryFilters(), s => s.SharedWithTeamId, t => t.Id, (s, t) => t.Name).FirstOrDefaultAsync(ct);
        string? name = inside, tenant = null;
        if (inside is not null)
        {
            tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        }
        else
        {
            var outside = await db.ChannelExternalShares.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.ChannelId == channelId && s.PartnerTeamId == teamId && s.TenantId == subscription.TenantId)
                .Select(s => new { s.PartnerTeamName, s.PartnerTenantId }).FirstOrDefaultAsync(ct);
            if (outside is null)
            {
                return null;
            }

            name = outside.PartnerTeamName;
            tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == outside.PartnerTenantId).Select(t => t.BlueIdTenantId)
                .FirstOrDefaultAsync(ct);
        }

        return JsonSerializer.SerializeToUtf8Bytes(new { id = teamId, displayName = name, isHostTeam = false, tenantId = tenant }, JsonSerializerOptions.Web);
    }

    /// <summary>The recording as Graph's callRecording gives it: id, meetingId, callId, createdDateTime, endDateTime, recordingContentUrl,
    /// meetingOrganizer.</summary>
    private async Task<byte[]?> RecordingJsonAsync(ChangeSubscription subscription, Guid recordingId, CancellationToken ct)
    {
        var recording = await db.Recordings.IgnoreQueryFilters().AsNoTracking().Where(r => r.Id == recordingId && r.TenantId == subscription.TenantId)
            .Select(r => new { r.Id, r.CallId, r.ConversationId, r.CreatedAt, r.EndedAt, r.StartedBy }).FirstOrDefaultAsync(ct);
        if (recording is null)
        {
            return null;
        }

        var meeting = await db.Meetings.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ConversationId == recording.ConversationId && m.TenantId == subscription.TenantId && m.DeletedAt == null)
            .Select(m => new { m.Id, m.OrganizerId }).FirstOrDefaultAsync(ct);
        var organiser = meeting?.OrganizerId ?? recording.StartedBy;
        var name = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == organiser).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == subscription.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            recording.Id, meetingId = meeting?.Id, recording.CallId, createdDateTime = recording.CreatedAt, endDateTime = recording.EndedAt,
            recordingContentUrl = $"/api/v1/recordings/{recording.Id}",
            meetingOrganizer = new { user = new { id = organiser, displayName = name, tenantId = tenant } },
        }, JsonSerializerOptions.Web);
    }

    /// <summary>The team as Graph's team resource gives it: id, createdDateTime, displayName, description, visibility, isArchived.</summary>
    private async Task<byte[]?> TeamJsonAsync(ChangeSubscription subscription, Guid teamId, CancellationToken ct)
    {
        var team = await db.Teams.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == teamId && t.TenantId == subscription.TenantId)
            .Select(t => new { t.Id, t.CreatedAt, t.Name, t.Description, t.Visibility, t.ArchivedAt }).FirstOrDefaultAsync(ct);
        return team is null ? null : JsonSerializer.SerializeToUtf8Bytes(new
        {
            team.Id, createdDateTime = team.CreatedAt, displayName = team.Name, team.Description,
            visibility = team.Visibility.ToString().ToLowerInvariant(), isArchived = team.ArchivedAt is not null,
        }, JsonSerializerOptions.Web);
    }

    private async Task<byte[]?> MessageJsonAsync(ChangeSubscription subscription, Guid messageId, CancellationToken ct)
    {
        var row = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (row is null)
        {
            return null;
        }

        MessageViews.ReadWindow window;
        if (subscription.UserId is { } person && subscription.ChannelId is null)
        {
            var member = await db.ConversationMembers.AsNoTracking()
                .FirstOrDefaultAsync(m => m.ConversationId == row.ConversationId && m.UserId == person && m.LeftAt == null, ct);
            if (member is null || row.Sequence < member.HistoryFromSequence || (member.HistoryToSequence is { } last && row.Sequence > last))
            {
                return null;
            }

            window = MessageViews.ReadWindow.Of(member);
        }
        else
        {
            // Everyone who reads the channel reads the whole post; the organisation's application reads everything.
            window = new MessageViews.ReadWindow(0, null);
        }

        var view = (await MessageViews.LoadAsync(db, [row], ct, new Dictionary<Guid, MessageViews.ReadWindow> { [row.ConversationId] = window }))[0];
        return JsonSerializer.SerializeToUtf8Bytes(SendMessageHandler.ToDto(view), JsonSerializerOptions.Web);
    }

    private async Task<bool> MayReadAsync(ChangeSubscription subscription, CancellationToken ct)
    {
        if (subscription.PresenceOf is not null || subscription.Recordings || subscription.MeetingCalls)
        {
            return true;
        }

        if (subscription.ConversationId is { } chat)
        {
            return await db.ConversationMembers.AnyAsync(m => m.ConversationId == chat && m.UserId == subscription.UserId && m.LeftAt == null, ct);
        }

        if ((subscription.Members || subscription.ChannelObjects || subscription.TeamObjects) && subscription.TeamId is { } team)
        {
            return await db.TeamMembers.AnyAsync(m => m.TeamId == team && m.UserId == subscription.UserId, ct);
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
    private static readonly TimeSpan PresenceEvery = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var presenceDue = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow >= presenceDue)
                {
                    presenceDue = DateTimeOffset.UtcNow + PresenceEvery;
                    await WatchPresenceAsync(stoppingToken);
                }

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

    private async Task WatchPresenceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            tenants = await scope.ServiceProvider.GetRequiredService<PresenceChangeWatch>().TenantsAsync(ct);
        }

        foreach (var tenant in tenants)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PresenceChangeWatch>().RunAsync(tenant, ct);
        }
    }
}
