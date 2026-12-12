using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// An organisation's application acting as itself (BlueID application token, <c>idtyp = app</c>, BlueID R7) on change subscriptions
/// (T-215, docs/00 D90): with <c>Chat.Messages.Read.All</c> it may subscribe to every chat of its organisation, with
/// <c>Channel.Messages.Read.All</c> to every channel message — Graph's /chats/getAllMessages (Chat.Read.All) and /teams/getAllMessages
/// (ChannelMessage.Read.All), application permissions only. No other path takes such a token.
/// </summary>
public static class AppSubscribers
{
    public const string PathPrefix = "/api/v1/subscriptions";
    public const string ChatsRole = "Chat.Messages.Read.All";
    public const string ChannelsRole = "Channel.Messages.Read.All";

    public static bool IsPath(PathString path) => path.StartsWithSegments(PathPrefix, StringComparison.Ordinal);

    /// <summary>The BlueID tenant of an application token carrying one of the two roles; null for any other token.</summary>
    public static string? AppTenant(ClaimsPrincipal p) =>
        p.FindFirstValue(BlueIdClaims.TokenSubjectType) == "app"
        && p.FindAll(BlueIdClaims.Roles).Any(c => c.Value is ChatsRole or ChannelsRole)
        && p.FindFirstValue(BlueIdClaims.Tenant) is { Length: > 0 } tid ? tid : null;

    public static bool IsApp(ClaimsPrincipal p) => p.FindFirstValue(BlueIdClaims.TokenSubjectType) == "app";

    public static bool Has(ClaimsPrincipal p, string role) => p.FindAll(BlueIdClaims.Roles).Any(c => c.Value == role);
}
