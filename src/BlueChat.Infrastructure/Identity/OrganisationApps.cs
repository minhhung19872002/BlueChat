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
/// (Graph Chat.Create), <c>POST /api/v1/chats</c>; with <c>Team.Manage.All</c> team changes (<see cref="ManagesTeams"/>); with
/// <c>Meetings.ReadWrite.All</c> (Graph OnlineMeetings.ReadWrite.All) <c>/api/v1/users/{id}/meetings</c>.
/// </summary>
public static class OrganisationApps
{
    public const string SubscriptionsPath = "/api/v1/subscriptions";
    public const string ChatsRole = "Chat.Messages.Read.All";
    public const string ChannelsRole = "Channel.Messages.Read.All";
    public const string PresenceRole = "Presence.Read.All";
    public const string TeamsRole = "Team.Read.All";
    public const string CreateChatsRole = "Chat.Create.All";
    public const string ManageTeamsRole = "Team.Manage.All";
    public const string MeetingsRole = "Meetings.ReadWrite.All";

    /// <summary>The role that opens this request for an organisation's application; null when no role does.</summary>
    public static string[]? Roles(string method, PathString path)
    {
        if (path.StartsWithSegments(SubscriptionsPath, StringComparison.Ordinal))
        {
            return [ChatsRole, ChannelsRole, TeamsRole, ManageTeamsRole, MeetingsRole];
        }

        var s = (path.Value ?? "").Trim('/').Split('/');
        if (HttpMethods.IsPost(method) && s is ["api", "v1", "chats"])
        {
            return [CreateChatsRole];
        }

        if (ManagesTeams(method, s))
        {
            return [ManageTeamsRole];
        }

        // api/v1/users/{u}/meetings[/{m}] — Graph /users/{userId}/onlineMeetings
        if ((s is ["api", "v1", "users", var organiser, "meetings"] && HttpMethods.IsPost(method) && Guid.TryParse(organiser, out _))
            || (s is ["api", "v1", "users", var of, "meetings", var meeting] && (HttpMethods.IsGet(method) || HttpMethods.IsPut(method)
                || HttpMethods.IsDelete(method)) && Guid.TryParse(of, out _) && Guid.TryParse(meeting, out _))
            || (s is ["api", "v1", "users", var reportsOf, "meetings", var reportsFor, "attendance-reports", ..] && HttpMethods.IsGet(method)
                && s.Length <= 8 && Guid.TryParse(reportsOf, out _) && Guid.TryParse(reportsFor, out _))
            || (s is ["api", "v1", "users", var recordedBy, "meetings", var recordedIn, "recordings", ..] && HttpMethods.IsGet(method)
                && s[7..] is [] or [_] or [_, "files", _] && Guid.TryParse(recordedBy, out _) && Guid.TryParse(recordedIn, out _))
            || (s is ["api", "v1", "users", var caller, "adhoc-calls", var adhoc, "recordings", ..] && HttpMethods.IsGet(method)
                && s[7..] is [] or [_] or [_, "files", _] && Guid.TryParse(caller, out _) && Guid.TryParse(adhoc, out _)))
        {
            return [MeetingsRole];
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
            || (s is ["api", "v1", "users", var teamsOf, "teams"] && Guid.TryParse(teamsOf, out _))
            || (s is ["api", "v1", "teams", var team] && Guid.TryParse(team, out _))
            || (s is ["api", "v1", "teams", var ofTeam, "members"] && Guid.TryParse(ofTeam, out _))
            || (s is ["api", "v1", "teams", var inTeam, "channels", var channel, "members" or "shares"] && Guid.TryParse(inTeam, out _)
                && Guid.TryParse(channel, out _)))
        {
            return [TeamsRole, ManageTeamsRole];
        }

        // api/v1/chats/{c}/messages/{m}, api/v1/users/{u}/chats/messages/delta (Graph /users/{id}/chats/getAllMessages/delta)
        if ((s is ["api", "v1", "chats", var chat, "messages", var message, ..] && Guid.TryParse(chat, out _) && Guid.TryParse(message, out _)
                && s[6..] is [] or ["hosted-contents"] or ["hosted-contents", _, "value"])
            || (s is ["api", "v1", "chats", var one, ..] && Guid.TryParse(one, out _) && s[4..] is [] or ["members"] or ["pinned-message"])
            || (s is ["api", "v1", "users", var chatsOf, "chats"] && Guid.TryParse(chatsOf, out _))
            || (s is ["api", "v1", "users", var person, "chats", "messages"] && Guid.TryParse(person, out _))
            || (s is ["api", "v1", "users", var deltaOf, "chats", "messages", "delta"] && Guid.TryParse(deltaOf, out _)))
        {
            return [ChatsRole];
        }

        // api/v1/teams/{t}/channels/messages (Graph /teams/{id}/channels/getAllMessages)
        if ((s is ["api", "v1", "teams", var allOf, "channels", "messages"] && Guid.TryParse(allOf, out _))
            || (s is ["api", "v1", "teams", var teamOf, "channels", var channelOf, "messages", ..] && Guid.TryParse(teamOf, out _)
                && Guid.TryParse(channelOf, out _) && s[7..] is [] or ["delta"]))
        {
            return [ChannelsRole];
        }

        // api/v1/teams/{t}/channels/{c}/posts/{p}/replies (GET; Graph …/messages/{id}/replies)
        if (s is ["api", "v1", "teams", var rt, "channels", var rc, "posts", var rp, "replies"] && Guid.TryParse(rt, out _) && Guid.TryParse(rc, out _)
            && Guid.TryParse(rp, out _))
        {
            return [ChannelsRole];
        }

        // api/v1/teams/{t}/channels/{c}/posts/{p}/messages/{m}
        return s is ["api", "v1", "teams", var t, "channels", var c, "posts", var p, "messages", var m, ..]
               && Guid.TryParse(t, out _) && Guid.TryParse(c, out _) && Guid.TryParse(p, out _) && Guid.TryParse(m, out _)
               && s[10..] is [] or ["hosted-contents"] or ["hosted-contents", _, "value"]
            ? [ChannelsRole]
            : null;
    }

    /// <summary>
    /// Team.Manage.All (Graph Team.Create, Channel.Create, TeamMember.ReadWrite.All, ChannelMember.ReadWrite.All, TeamSettings.ReadWrite.All):
    /// creating a team (with its owner) or a channel, changing a team's name, description and settings, archiving, and team and channel
    /// members. Not deleting a team or a channel, nor renaming a channel.
    /// </summary>
    private static bool ManagesTeams(string method, string[] s)
    {
        static bool Id(string value) => Guid.TryParse(value, out _);
        var post = HttpMethods.IsPost(method);
        var put = HttpMethods.IsPut(method);
        var delete = HttpMethods.IsDelete(method);
        return s switch
        {
            ["api", "v1", "teams"] => post,
            ["api", "v1", "teams", var t] => put && Id(t),
            ["api", "v1", "teams", var t, "settings"] => put && Id(t),
            ["api", "v1", "teams", var t, "archive" or "unarchive"] => post && Id(t),
            ["api", "v1", "teams", var t, "members"] => post && Id(t),
            ["api", "v1", "teams", var t, "members", var u] => (put || delete) && Id(t) && Id(u),
            ["api", "v1", "teams", var t, "channels"] => post && Id(t),
            ["api", "v1", "teams", var t, "channels", var c, "members"] => post && Id(t) && Id(c),
            ["api", "v1", "teams", var t, "channels", var c, "members", var u] => (put || delete) && Id(t) && Id(c) && Id(u),
            _ => false,
        };
    }

    /// <summary>The BlueID tenant of an application token holding a role that opens this request; null for any other token or request.</summary>
    public static string? AppTenant(ClaimsPrincipal p, string method, PathString path) =>
        IsApp(p) && Roles(method, path) is { } roles && p.FindAll(BlueIdClaims.Roles).Any(c => roles.Contains(c.Value))
        && p.FindFirstValue(BlueIdClaims.Tenant) is { Length: > 0 } tid ? tid : null;

    public static bool IsApp(ClaimsPrincipal p) => p.FindFirstValue(BlueIdClaims.TokenSubjectType) == "app";

    public static bool Has(ClaimsPrincipal p, string role) => p.FindAll(BlueIdClaims.Roles).Any(c => c.Value == role);
}

/// <summary>
/// An organisation's application managing teams (role Team.Manage.All): the request acts as the application's own user, which team rules
/// treat like an admin — an owner of every team without being a member (docs/00 D89).
/// </summary>
public sealed class OrganisationAppCaller
{
    public string? ClientId { get; private set; }

    public bool ManagesTeams => ClientId is not null;

    internal void Set(string clientId) => ClientId = clientId;
}
