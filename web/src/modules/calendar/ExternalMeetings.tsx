import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { CallTicket } from "../../api/calls";
import { externalChannelsApi } from "../../api/externalChannels";
import { externalMeetingsApi, type ExternalMeeting as Invitation } from "../../api/externalMeetings";
import type { CallConnection } from "../../media/callConnection";
import { enterExternalMeeting, ExternalMeeting } from "../teams/ExternalMeeting";

/**
 * Meetings of other organisations the person is invited to (T-239): answered and joined through the organisation that holds them, as
 * the person themselves. Nothing shows when there are none.
 */
export function ExternalMeetingsSection({ timeZone }: { timeZone: string }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: ["external-meetings"], queryFn: externalMeetingsApi.list, refetchInterval: 60_000 });
  const [room, setRoom] = useState<{ connection: CallConnection; ticket: CallTicket } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone });
  const run = async (action: () => Promise<void>) => {
    setError(null);
    try { await action(); } catch (problem) { setError(problem instanceof ApiError ? problem.title : t("calendar.externalFailed")); }
  };
  if (room) return <ExternalMeeting connection={room.connection} ticket={room.ticket} onLeave={() => setRoom(null)} />;
  const meetings = list.data ?? [];
  if (meetings.length === 0) return null;
  return (
    <section className="bc-calendar-external" aria-label={t("calendar.externalTitle")}>
      <h2>{t("calendar.externalTitle")}</h2>
      <ul>
        {meetings.map((m: Invitation) => <li key={`${m.hostId}:${m.meetingId}`}>
          <strong>{m.title}</strong>
          <span>{when.format(new Date(m.startAt))} · {t("calendar.externalFrom", { organizer: m.organizer, organisation: m.hostName })}</span>
          <span>{t(`meeting.response${m.response}`)}</span>
          <span className="bc-meeting-actions">
            {([1, 2, 3] as const).map((answer) => <button key={answer} type="button" disabled={m.response === answer}
              onClick={() => void run(async () => {
                await externalMeetingsApi.respond(m, answer);
                await queryClient.invalidateQueries({ queryKey: ["external-meetings"] });
              })}>{t(answer === 1 ? "meeting.accept" : answer === 2 ? "meeting.tentative" : "meeting.decline")}</button>)}
            <button type="button" className="bc-primary" onClick={() => void run(async () => {
              const call = await externalMeetingsApi.join(m);
              const ticket = await externalChannelsApi.ticket(m, call.id);
              setRoom({ connection: enterExternalMeeting(m, ticket), ticket });
            })}>{t("calendar.externalJoin")}</button>
          </span>
        </li>)}
      </ul>
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </section>
  );
}
