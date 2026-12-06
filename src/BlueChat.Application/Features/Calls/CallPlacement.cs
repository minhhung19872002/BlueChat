using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Media;

namespace BlueChat.Application.Features.Calls;

/// <summary>
/// Which media node someone joins a call on (docs/00 D62). Everyone joins the node hosting the call (origin) — except a town
/// hall's audience once the origin is busy: they go to the live node with the most room (an edge). The edge learns where to
/// relay from, with a Relay ticket for the origin, over Valkey (never through a browser). Presenters and organisers always
/// stay on the origin.
/// </summary>
public sealed class CallPlacement(MediaNodes nodes, CallTicketKeys keys)
{
    /// <summary>The share of the origin's capacity the audience may fill before it overflows to edges (room kept for the stage).</summary>
    public const double EdgeFrom = 0.8;

    public async Task<MediaNodeInfo> PlaceAsync(Call call, Meeting? meeting, CallRole? role, DateTimeOffset now)
    {
        var live = await nodes.LiveAsync();
        var origin = live.FirstOrDefault(n => n.Id == call.NodeId) ?? throw new AppException(503, "media_unavailable");
        if (meeting?.Type != MeetingType.TownHall || role != CallRole.Attendee || origin.Participants < origin.Capacity * EdgeFrom)
        {
            return origin;
        }

        var edge = live.Where(n => n.Id != origin.Id && n.Participants < n.Capacity)
            .OrderBy(n => (double)n.Participants / Math.Max(1, n.Capacity)).ThenBy(n => n.Id, StringComparer.Ordinal).FirstOrDefault();
        if (edge is null)
        {
            return origin; // no other node: the origin takes them while it has room at all
        }

        var relay = await keys.SignAsync(new CallTicketClaims(call.Id, call.TenantId, Guid.Empty, "relay:" + edge.Id, CallPermissions.Relay, origin.Id,
            now.ToUnixTimeSeconds(), now.Add(CallTicket.RelayLifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")));
        await nodes.SendAsync(edge.Id, new NodeCommand(call.Id, NodeAction.Upstream, Upstream: origin.RelayUrl, Ticket: relay));
        return edge;
    }
}
