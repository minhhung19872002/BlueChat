import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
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

/**
 * The room, once entered. `suspectedOrganizer` names an organiser suspected of posing as someone else (T-520; Microsoft Support "Protect
 * against impersonation attempts in Microsoft Teams meetings and calls", read 2026-12-14: a warning about the organizer "also appears
 * in the meeting"): the warning stays over the meeting, with leaving one click away.
 */
export function ExternalMeeting({ connection, ticket, onLeave, suspectedOrganizer, chatHost = null }: {
  connection: CallConnection; ticket: CallTicket; onLeave: () => void; suspectedOrganizer?: string | null;
  /** Whose meeting it is, when the person has its chat (T-1015); a channel's meeting has its post instead. */
  chatHost?: string | null;
}) {
  const { t } = useTranslation();
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  useEffect(() => connection.subscribe(setSnapshot), [connection]);
  if (!snapshot) return null;
  const leave = () => { connection.leave(); onLeave(); };
  return <>
    {suspectedOrganizer && <p className="bc-call-scam" role="alert"><strong>{t("call.scamSuspected")}</strong>{" "}
      {t("calendar.externalScamInMeeting", { name: suspectedOrganizer })}{" "}
      <button type="button" onClick={leave}>{t("calendar.externalLeave")}</button></p>}
    <CallView snapshot={snapshot} connection={connection} callId={ticket.callId} role={ticket.role ?? null} permissions={ticket.permissions ?? 0} chatHost={chatHost}
      cartCaptions={ticket.cartCaptions === true} onHangUp={leave} />
  </>;
}
