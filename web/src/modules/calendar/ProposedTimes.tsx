import { useState } from "react";
import { useTranslation } from "react-i18next";
import { MeetingResponse, meetingsApi, type Meeting } from "../../api/meetings";
import { dateFormat } from "../../format";
import { civilDayOf } from "./calendarDates";
import { datesText, daysOf, lengthInDays } from "./wholeDays";
import { useWhen, wallTime, WhenFields } from "./WhenFields";

/**
 * Another time for a meeting (T-1007; Microsoft Learn "Propose new meeting times", read 2026-12-27): an invitee may "accept tentatively or
 * decline" and propose an alternative, and "The organizer can accept a proposal by adjusting the meeting time as appropriate".
 */
export function ProposeTime({ meeting, timeZone, onDone }: { meeting: Meeting; timeZone: string; onDone: () => void }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  if (!open) return <button type="button" onClick={() => setOpen(true)}>{t("meeting.proposeTime")}</button>;
  return <ProposeForm meeting={meeting} timeZone={timeZone} onClose={() => setOpen(false)} onDone={onDone} />;
}

function ProposeForm({ meeting, timeZone, onClose, onDone }: { meeting: Meeting; timeZone: string; onClose: () => void; onDone: () => void }) {
  const { t } = useTranslation();
  const start = new Date(meeting.startAt);
  const { first, last } = daysOf(meeting, timeZone);
  const when = useWhen({ date: first.toISOString().slice(0, 10), ...(meeting.allDay ? { days: lengthInDays(first, last), zone: meeting.timeZone } : {}), time: wallTime(start, timeZone),
    minutes: Math.max(1, Math.round((new Date(meeting.endAt).getTime() - start.getTime()) / 60_000)), start: meeting.allDay ? undefined : meeting.startAt }, timeZone);
  const [declines, setDeclines] = useState(false);
  const [note, setNote] = useState("");
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const begins = when.startOn(when.date);
  const ready = !Number.isNaN(begins.getTime()) && !when.problem && (meeting.allDay
    ? new Date(`${when.date}T00:00:00Z`) > civilDayOf(new Date(), timeZone) && (when.date !== first.toISOString().slice(0, 10) || when.lastDate !== last.toISOString().slice(0, 10))
    : begins > new Date() && (begins.getTime() !== start.getTime() || begins.getTime() + when.minutes * 60_000 !== new Date(meeting.endAt).getTime()));
  return <form className="bc-calendar-rsvp" aria-label={t("meeting.proposeTime")} onSubmit={(event) => {
    event.preventDefault();
    setSending(true);
    setFailed(false);
    void meetingsApi.respond(meeting.id, declines ? MeetingResponse.Declined : MeetingResponse.Tentative, note.trim() || undefined, undefined,
      when.span(when.date))
      .then(() => { onClose(); onDone(); }, () => { setSending(false); setFailed(true); });
  }}>
    <WhenFields when={when} dateLabel={t("meeting.date")} kindFixed />
    <label>{t("meeting.rsvpAnswer")}
      <select value={declines ? "declined" : "tentative"} onChange={(event) => setDeclines(event.target.value === "declined")}>
        <option value="tentative">{t("meeting.tentative")}</option>
        <option value="declined">{t("meeting.decline")}</option>
      </select></label>
    <label>{t("meeting.rsvpNote")}<textarea value={note} maxLength={500} rows={2} onChange={(event) => setNote(event.target.value)} /></label>
    <button type="submit" disabled={!ready || sending}>{t("meeting.proposeSend")}</button>
    <button type="button" onClick={onClose}>{t("chat.cancel")}</button>
    {failed && <p role="alert">{t("meeting.rsvpFailed")}</p>}
  </form>;
}

/** The times proposed for a meeting: the organiser takes one, whoever proposed sees theirs. */
export function ProposedTimes({ meeting, me, timeZone, onDone }: { meeting: Meeting; me: string | undefined; timeZone: string; onDone: () => void }) {
  const { t, i18n } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const proposed = meeting.invitees.filter((i) => (i.userId || i.email) && i.proposedStartAt && i.proposedEndAt);
  if (proposed.length === 0) return null;
  const range = dateFormat(i18n.language, { timeZone, weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });
  const mine = meeting.organizerId === me;
  return <ul className="bc-calendar-proposals" aria-label={t("meeting.proposedTimes")}>
    {proposed.map((i) => {
      const time = meeting.allDay ? datesText({ startAt: i.proposedStartAt!, endAt: i.proposedEndAt!, allDay: true, timeZone: meeting.timeZone }, timeZone, i18n.language)
        : range.formatRange(new Date(i.proposedStartAt!), new Date(i.proposedEndAt!));
      return <li key={i.userId ?? i.email}>
        <span>{i.userId && i.userId === me ? t("meeting.youProposed", { time }) : t("meeting.someoneProposed", { name: i.displayName ?? i.email ?? "", time })}</span>
        {mine && new Date(i.proposedStartAt!) > new Date() && <button type="button" disabled={busy} onClick={() => {
          setBusy(true);
          setFailed(false);
          void meetingsApi.acceptProposal(meeting.id, i.userId ? { userId: i.userId } : { email: i.email! }, i.proposedStartAt!).then(onDone, () => { setFailed(true); onDone(); }).finally(() => setBusy(false));
        }}>{t("meeting.useProposed")}</button>}
      </li>;
    })}
    {failed && <li role="alert">{t("meeting.useProposedFailed")}</li>}
  </ul>;
}
