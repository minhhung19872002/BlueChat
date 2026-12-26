import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { civilDayOf, zonedInstant } from "./calendarDates";

/** The lengths offered at a touch, in minutes; any other comes from the end time. */
const LENGTHS = [15, 30, 45, 60, 90, 120, 180, 240, 480];
/** The longest a meeting may be (the server's MeetingRules.MaxLength). */
export const MAX_MINUTES = 24 * 60;

/** The wall-clock time ("HH:MM") of an instant in a time zone. */
export function wallTime(instant: Date, timeZone: string): string {
  const parts = dateTimeFormat("en-GB", { timeZone, hour: "2-digit", minute: "2-digit", hourCycle: "h23" }).formatToParts(instant);
  return `${parts.find((p) => p.type === "hour")?.value ?? "09"}:${parts.find((p) => p.type === "minute")?.value ?? "00"}`;
}

const dayText = (instant: Date, timeZone: string) => civilDayOf(instant, timeZone).toISOString().slice(0, 10);

/** The instant of a date and time as typed; null while either is missing or no such day exists. */
function instantOf(date: string, time: string, timeZone: string): number | null {
  const day = Date.parse(`${date}T00:00:00Z`);
  const [hours, minutes] = time.split(":").map(Number);
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date) || Number.isNaN(day) || !/^\d{2}:\d{2}/.test(time)) return null;
  return zonedInstant(new Date(day), hours! * 60 + minutes!, timeZone).getTime();
}

const lengthBetween = (from: number | null, to: number | null) => (from === null || to === null ? null : Math.round((to - from) / 60_000));
const fits = (minutes: number | null): minutes is number => minutes !== null && minutes > 0 && minutes <= MAX_MINUTES;

/**
 * When a meeting is (T-998): its start and its length. The length is real time, so across a change of the clocks it is what people will sit
 * through; the end shown follows from it, and typing an end sets it. An end that cannot be (before the start, or more than a day later) stays as
 * typed, with its reason, until it or the start is put right.
 */
export function useWhen(initial: { date: string; time: string; minutes: number; start?: string }, timeZone: string) {
  const [start, setStart] = useState({ date: initial.date, time: initial.time });
  const [minutes, setMinutes] = useState(initial.minutes);
  const [typed, setTyped] = useState<{ date: string; time: string } | null>(null);
  // A meeting whose start is left alone keeps the very instant it had: 01:30 comes twice when the clocks go back.
  const at = (when: { date: string; time: string }) =>
    initial.start && when.date === initial.date && when.time === initial.time ? new Date(initial.start).getTime() : instantOf(when.date, when.time, timeZone);
  const begins = at(start);
  const ends = begins === null ? null : new Date(begins + minutes * 60_000);
  const end = typed ?? (ends ? { date: dayText(ends, timeZone), time: wallTime(ends, timeZone) } : { date: start.date, time: "" });
  const between = typed ? lengthBetween(begins, instantOf(typed.date, typed.time, timeZone)) : minutes;
  const problem = !typed || begins === null || fits(between) ? null : between === null ? "missing" as const : between <= 0 ? "before" as const : "long" as const;
  return {
    ...start, minutes, end, problem,
    /** The start as an instant, of the day given when that is another (a repeating meeting's first). */
    startOn: (day: string) => new Date(at({ ...start, date: day }) ?? Number.NaN),
    /** Moving the start keeps the length; an end waiting to be put right is taken once it fits. */
    move: (change: { date?: string; time?: string }) => {
      const next = { ...start, ...change };
      setStart(next);
      const length = typed ? lengthBetween(at(next), instantOf(typed.date, typed.time, timeZone)) : null;
      if (fits(length)) { setMinutes(length); setTyped(null); }
    },
    finish: (change: { date?: string; time?: string }) => {
      const next = { ...end, ...change };
      // The end shown already: nothing new, and an hour that comes twice stays the one it was.
      const length = lengthBetween(begins, instantOf(next.date, next.time, timeZone));
      if (fits(length)) { setMinutes(length); setTyped(null); } else setTyped(next);
    },
    last: (length: number) => { setMinutes(length); setTyped(null); },
  };
}

/** The start, the end and the length of a meeting in the scheduling form. */
export function WhenFields({ when, dateLabel, dateFixed = false }: { when: ReturnType<typeof useWhen>; dateLabel: string; dateFixed?: boolean }) {
  const { t } = useTranslation();
  const named = (length: number) => {
    const [hours, rest] = [Math.floor(length / 60), length % 60];
    return hours === 0 ? t("meeting.minutes", { count: rest }) : rest === 0 ? t("meeting.hours", { count: hours }) : t("meeting.hoursMinutes", { hours, minutes: rest });
  };
  const wrong = when.problem ? { "aria-invalid": true, "aria-describedby": "bc-meeting-end-problem" } : {};
  return <>
    <div className="bc-meeting-when">
      <label>{dateLabel}<input type="date" value={when.date} disabled={dateFixed} onChange={(e) => when.move({ date: e.target.value })} /></label>
      <label>{t("meeting.time")}<input type="time" value={when.time} onChange={(e) => when.move({ time: e.target.value })} /></label>
    </div>
    <div className="bc-meeting-when">
      <label>{t("meeting.endDate")}<input type="date" value={when.end.date} min={when.date} {...wrong} onChange={(e) => when.finish({ date: e.target.value })} /></label>
      <label>{t("meeting.endTime")}<input type="time" value={when.end.time} {...wrong} onChange={(e) => when.finish({ time: e.target.value })} /></label>
      <label>{t("meeting.length")}
        <select value={when.problem ? "" : when.minutes} onChange={(e) => when.last(Number(e.target.value))}>
          {when.problem && <option value="" disabled>—</option>}
          {[...new Set([...LENGTHS, when.minutes])].sort((a, b) => a - b).map((length) => <option key={length} value={length}>{named(length)}</option>)}
        </select>
      </label>
    </div>
    {when.problem && <p id="bc-meeting-end-problem" className="bc-meeting-problem" role="alert">{t(`meeting.end_${when.problem}`)}</p>}
  </>;
}
