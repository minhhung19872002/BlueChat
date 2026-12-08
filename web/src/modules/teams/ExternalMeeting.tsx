import { useEffect, useState } from "react";
import { externalChannelsApi } from "../../api/externalChannels";
import type { CallTicket } from "../../api/calls";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "../../media/callConnection";
import { CallView } from "../../media/CallView";
import "../../media/calls.css";

/**
 * Enters a meeting of another organisation — of its shared channel (T-073, docs/00 D92) or one it invited the person to (T-239): the room's ticket comes through the host and the media
 * node does the rest, as for a guest. Reconnecting asks the host for a fresh ticket.
 */
export function enterExternalMeeting(channel: { hostId: string }, ticket: CallTicket): CallConnection {
  const connection = new CallConnection(ticket.participant, VIDEO_TILES, true, async () => {
    const again = await externalChannelsApi.ticket(channel, ticket.callId);
    return { signalUrl: again.signalUrl, ticket: again.ticket };
  });
  connection.onQuality = (summary) => void externalChannelsApi.reportQuality(channel, ticket.callId, summary).catch(() => undefined);
  void connection.join(ticket.signalUrl, ticket.ticket).catch(() => undefined);
  return connection;
}

/** The room, once entered. */
export function ExternalMeeting({ connection, ticket, onLeave }: { connection: CallConnection; ticket: CallTicket; onLeave: () => void }) {
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  useEffect(() => connection.subscribe(setSnapshot), [connection]);
  if (!snapshot) return null;
  return <CallView snapshot={snapshot} connection={connection} callId={ticket.callId} role={ticket.role ?? null} permissions={ticket.permissions ?? 0}
    onHangUp={() => { connection.leave(); onLeave(); }} />;
}
