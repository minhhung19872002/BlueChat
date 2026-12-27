import { datesText } from "./wholeDays";
import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { ApiError } from "../../api/client";
import type { CallTicket } from "../../api/calls";
import { externalChannelsApi } from "../../api/externalChannels";
import { externalMeetingsApi, type ExternalMeeting as Invitation } from "../../api/externalMeetings";
import type { CallConnection } from "../../media/callConnection";
import { GuestChat } from "../../media/GuestChat";
import { enterExternalMeeting, ExternalMeeting } from "../teams/ExternalMeeting";
import "../../media/calls.css";
import "./EventQaSheet.css";

/**
 * Meetings of other organisations the person is invited to (T-239): answered and joined through the organisation that holds them, as
 * the person themselves. Nothing shows when there are none.
 */
export function ExternalMeetingsSection({ timeZone }: { timeZone: string }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: ["external-meetings"], queryFn: externalMeetingsApi.list, refetchInterval: 60_000 });
  const [room, setRoom] = useState<{ connection: CallConnection; ticket: CallTicket; suspectedOrganizer: string | null; hostId: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  // A meeting whose organiser is suspected of posing as someone else (T-518): "Join anyway" or "Cancel" first.
  // The chat of a meeting I accepted, before and after it (T-1018).
  const [chatOf, setChatOf] = useState<Invitation | null>(null);
  const [warned, setWarned] = useState<string | null>(null);
  const when = dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone });
  const run = async (action: () => Promise<void>) => {
    setError(null);
    try { await action(); } catch (problem) { setError(problem instanceof ApiError ? problem.title : t("calendar.externalFailed")); }
  };
  const join = async (m: Invitation) => {
    const call = await externalMeetingsApi.join(m);
    const ticket = await externalChannelsApi.ticket(m, call.id);
    setRoom({ connection: enterExternalMeeting(m, ticket), ticket, suspectedOrganizer: m.scamSuspected ? m.organizer : null, hostId: m.hostId });
  };
  if (room) return <ExternalMeeting connection={room.connection} ticket={room.ticket} onLeave={() => setRoom(null)} suspectedOrganizer={room.suspectedOrganizer} chatHost={room.hostId} />;
  const meetings = list.data ?? [];
  if (meetings.length === 0) return null;
  return (
    <section className="bc-calendar-external" aria-label={t("calendar.externalTitle")}>
      <h2>{t("calendar.externalTitle")}</h2>
      <ul>
        {meetings.map((m: Invitation) => <li key={`${m.hostId}:${m.meetingId}`}>
          <strong>{m.title}</strong>
          <span>{m.allDay ? datesText(m, timeZone, i18n.language, { dateStyle: "medium" }) : when.format(new Date(m.startAt))} · {t("calendar.externalFrom", { organizer: m.organizer, organisation: m.hostName })}</span>
          <span>{t(`meeting.response${m.response}`)}</span>
          {m.scamSuspected && <p className="bc-call-scam"><strong>{t("call.scamSuspected")}</strong> {t("calendar.externalScamHint", { name: m.organizer })}</p>}
          <span className="bc-meeting-actions">
            {([1, 2, 3] as const).map((answer) => <button key={answer} type="button" disabled={m.response === answer}
              onClick={() => void run(async () => {
                await externalMeetingsApi.respond(m, answer);
                await queryClient.invalidateQueries({ queryKey: ["external-meetings"] });
              })}>{t(answer === 1 ? "meeting.accept" : answer === 2 ? "meeting.tentative" : "meeting.decline")}</button>)}
            {m.response === 1 && <button type="button" aria-label={t("calendar.externalChatOf", { title: m.title })} onClick={() => { setError(null); setChatOf(m); }}>{t("meeting.openChat")}</button>}
            {warned === `${m.hostId}:${m.meetingId}` ? <>
              <button type="button" onClick={() => setWarned(null)}>{t("calendar.externalCancel")}</button>
              <button type="button" className="bc-primary" onClick={() => { setWarned(null); void run(() => join(m)); }}>{t("calendar.externalJoinAnyway")}</button>
            </> : <button type="button" className="bc-primary" onClick={() => m.scamSuspected ? setWarned(`${m.hostId}:${m.meetingId}`) : void run(() => join(m))}>
              {t("calendar.externalJoin")}</button>}
          </span>
        </li>)}
      </ul>
      {chatOf && <div className="bc-qa-sheet" onKeyDown={(event) => { if (event.key === "Escape") setChatOf(null); }}>
        <GuestChat hostId={chatOf.hostId} meetingId={chatOf.meetingId} open onClose={() => setChatOf(null)} onNews={() => undefined}
          onOff={() => { setChatOf(null); setError(t("calendar.externalChatOff")); }} />
      </div>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </section>
  );
}
