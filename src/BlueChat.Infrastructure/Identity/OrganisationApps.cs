using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// An organisation's application acting as itself (BlueID application token, <c>idtyp = app</c>, BlueID R7), with Graph's application
/// permissions for messages (T-215, docs/00 D90): <c>Chat.Messages.Read.All</c> (Graph Chat.Read.All) subscribes to every chat of its
/// organisation and reads any chat message; <c>Channel.Messages.Read.All</c> (ChannelMessage.Read.All) the same for channel messages.
/// Only these requests take such a token: change subscriptions, <c>GET /api/v1/chats/{id}/messages/{id}</c> and
/// <c>GET /api/v1/teams/{id}/channels/{id}/posts/{id}/messages/{id}</c> — the addresses its notifications name — and, with
/// <c>Presence.Read.All</c> (Graph Presence.Read.All), <c>GET /api/v1/presence?ids=</c> for people of its organisation; with
/// <c>Team.Read.All</c> (Graph Team.ReadBasic.All, Channel.ReadBasic.All, TeamMember.Read.All), <c>GET /api/v1/teams</c>,
/// <c>/teams/{id}</c>, <c>/teams/{id}/members</c> and <c>/teams/{id}/channels/{id}/members</c>; with <c>Chat.Create.All</c>
/// (Graph Chat.Create), <c>POST /api/v1/chats</c>.
/// </summary>
public static class OrganisationApps
{
    public const string SubscriptionsPath = "/api/v1/subscriptions";
    public const string ChatsRole = "Chat.Messages.Read.All";
    public const string ChannelsRole = "Channel.Messages.Read.All";
    public const string PresenceRole = "Presence.Read.All";
    public const string TeamsRole = "Team.Read.All";
    public const string CreateChatsRole = "Chat.Create.All";

    /// <summary>The role that opens this request for an organisation's application; null when no role does.</summary>
    public static string[]? Roles(string method, PathString path)
    {
        if (path.StartsWithSegments(SubscriptionsPath, StringComparison.Ordinal))
        {
            return [ChatsRole, ChannelsRole];
        }

        var s = (path.Value ?? "").Trim('/').Split('/');
        if (HttpMethods.IsPost(method) && s is ["api", "v1", "chats"])
        {
            return [CreateChatsRole];
        }

        if (!HttpMethods.IsGet(method))
        {
            return null;
        }

        if (s is ["api", "v1", "presence"])
        {
            return [PresenceRole];
        }

        if (s is ["api", "v1", "teams"]
            || (s is ["api", "v1", "teams", var team] && Guid.TryParse(team, out _))
            || (s is ["api", "v1", "teams", var ofTeam, "members"] && Guid.TryParse(ofTeam, out _))
            || (s is ["api", "v1", "teams", var inTeam, "channels", var channel, "members"] && Guid.TryParse(inTeam, out _) && Guid.TryParse(channel, out _)))
        {
            return [TeamsRole];
        }

        // api/v1/chats/{c}/messages/{m}
        if (s is ["api", "v1", "chats", var chat, "messages", var message] && Guid.TryParse(chat, out _) && Guid.TryParse(message, out _))
        {
            return [ChatsRole];
        }

        // api/v1/teams/{t}/channels/{c}/posts/{p}/messages/{m}
        return s is ["api", "v1", "teams", var t, "channels", var c, "posts", var p, "messages", var m]
               && Guid.TryParse(t, out _) && Guid.TryParse(c, out _) && Guid.TryParse(p, out _) && Guid.TryParse(m, out _)
            ? [ChannelsRole]
            : null;
    }

    /// <summary>The BlueID tenant of an application token holding a role that opens this request; null for any other token or request.</summary>
    public static string? AppTenant(ClaimsPrincipal p, string method, PathString path) =>
        IsApp(p) && Roles(method, path) is { } roles && p.FindAll(BlueIdClaims.Roles).Any(c => roles.Contains(c.Value))
        && p.FindFirstValue(BlueIdClaims.Tenant) is { Length: > 0 } tid ? tid : null;

    public static bool IsApp(ClaimsPrincipal p) => p.FindFirstValue(BlueIdClaims.TokenSubjectType) == "app";

    public static bool Has(ClaimsPrincipal p, string role) => p.FindAll(BlueIdClaims.Roles).Any(c => c.Value == role);
}
