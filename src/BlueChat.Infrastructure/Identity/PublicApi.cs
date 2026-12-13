using System.Security.Claims;
using BlueChat.Infrastructure.Configuration;
using Microsoft.AspNetCore.Http;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// The public API (T-215, docs/00 D89): what an application other than BlueChat's own may call for a person, by the delegated scopes
/// BlueID gave it (contract 1.26, 3.1; the list BlueChat sent as R4). As in Microsoft Graph, each scope opens one kind of data and
/// "ReadWrite" includes reading; nothing else — admin, files, settings, realtime, apps' tokens — is open to other applications.
/// BlueChat's own clients (the web BFF and its desktop shell) keep the whole API under chat.read / chat.write.
/// </summary>
public static class PublicApi
{
    public const string ChannelRead = "channel.read";
    public const string ChannelMessagesRead = "channel.messages.read";
    public const string ChannelMessagesSend = "channel.messages.send";
    public const string TeamManage = "team.manage";
    public const string MeetingsReadWrite = "meetings.readwrite";
    public const string MeetingsArtifactsRead = "meetings.artifacts.read";
    public const string PresenceRead = "presence.read";

    /// <summary>Every delegated scope of BlueChat's resource an application may hold.</summary>
    public static readonly IReadOnlyList<string> Delegated =
    [
        BlueIdClaims.ReadScope, BlueIdClaims.WriteScope, ChannelRead, ChannelMessagesRead, ChannelMessagesSend, TeamManage,
        MeetingsReadWrite, MeetingsArtifactsRead, PresenceRead,
    ];

    /// <summary>The token was issued to BlueChat's own client (<c>client_id</c>, or <c>azp</c> of an ID token flow).</summary>
    public static bool IsFirstParty(ClaimsPrincipal principal, BcSettings settings)
    {
        var client = principal.FindFirstValue("client_id") ?? principal.FindFirstValue("azp");
        return client is not null && (client == settings.BlueIdClientId || settings.FirstPartyClients.Contains(client));
    }

    /// <summary>Whether a token of another application with these scopes may make this request.</summary>
    public static bool Allows(ClaimsPrincipal principal, string method, PathString path) =>
        Required(method, path) is { } scopes && scopes.Any(scope => BlueIdClaims.HasScope(principal, scope));

    /// <summary>The scopes any one of which opens the request; null: not part of the public API.</summary>
    public static IReadOnlyList<string>? Required(string method, PathString path)
    {
        var read = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        var segments = (path.Value ?? "").Trim('/').Split('/');
        if (segments.Length < 3 || segments[0] != "api" || segments[1] != "v1")
        {
            return null;
        }

        string? At(int i) => segments.Length > i ? segments[i] : null;
        switch (segments[2])
        {
            case "me" when read && segments.Length == 3:
                return Delegated;
            case "people" when read:
                return [BlueIdClaims.ReadScope, BlueIdClaims.WriteScope, ChannelRead, TeamManage];
            case "chats":
                // Chat tabs carry websites that are not messages; files and images are not in the public API.
                return At(4) is "tabs" or "image" ? null
                    : read ? [BlueIdClaims.ReadScope, BlueIdClaims.WriteScope] : [BlueIdClaims.WriteScope];
            case "teams":
                if (At(4) == "channels" && At(6) == "posts")
                {
                    return read ? [ChannelMessagesRead] : [ChannelMessagesSend];
                }

                // Files, tabs, webhooks, guests and codes of a team are not in the public API.
                if (At(6) is "files" or "folders" or "tabs" || At(4) is "outgoing-webhooks" or "guests" or "code" or "link" or "image"
                    || At(3) is "join-with-code")
                {
                    return null;
                }

                return read ? [ChannelRead, TeamManage] : [TeamManage];
            case "meetings":
                if (At(4) is "recap" && read)
                {
                    return [MeetingsArtifactsRead];
                }

                return At(4) is "webinar" or "townhall" or "breakouts" or "rooms" ? null : [MeetingsReadWrite];
            case "presence" when read:
                return [PresenceRead];
            case "subscriptions":
                // Which resource the token may subscribe to is checked with the request (D90).
                return [BlueIdClaims.ReadScope, BlueIdClaims.WriteScope, ChannelMessagesRead, ChannelRead, TeamManage, PresenceRead,
                    MeetingsArtifactsRead];
            default:
                return null;
        }
    }
}
