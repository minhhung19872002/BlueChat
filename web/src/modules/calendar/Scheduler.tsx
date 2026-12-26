import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { PersonFace } from "../../presence/PersonPhoto";
import { meetingsApi, type PersonAvailability } from "../../api/meetings";
import { AttendeeTimes, attendeeTimes } from "./AttendeeTimes";
import { addDays, zonedInstant } from "./calendarDates";

const FIRST_HOUR = 7;
const LAST_HOUR = 20;
const SLOT = 30;
const SUGGESTIONS = 3;
const slots = Array.from({ length: ((LAST_HOUR - FIRST_HOUR) * 60) / SLOT }, (_, index) => FIRST_HOUR * 60 + index * SLOT);
const clock = (minutes: number) => `${String(Math.floor(minutes / 60)).padStart(2, "0")}:${String(minutes % 60).padStart(2, "0")}`;

/**
 * The scheduler of a new meeting (T-347): one row per person, half hours from 07:00 to 20:00 of the chosen day in the meeting's time zone;
 * busy and tentative times shaded, the meeting's own time marked; choosing a free half hour moves the meeting there. Microsoft Support
 * "Schedule a meeting in Microsoft Teams" (read 2026-12-13): "Shaded areas show when attendees are busy or have tentative meetings."
 * Time outside someone's work hours (T-485) is greyed and does not count as free. Under the grid, the chosen time where the attendees are (T-983).
 */
export function Scheduler({ date, timeZone, time, minutes, people, outside = [], repeats, onPick, load = meetingsApi.availability, except }: {
  date: string; timeZone: string; time: string; minutes: number;
  /** `self`: the organiser, whose own time the form already shows. */
  people: { userId: string; label: string; self?: boolean }[];
  /** People invited by e-mail: they have no row, and nobody knows their time zone. */
  outside?: string[];
  /** The meeting repeats: the times shown are those of its first day. */
  repeats?: boolean;
  onPick: (time: string) => void;
  /** Where availability comes from (the preview page gives sample data). */
  load?: (userIds: string[], from: string, to: string, except?: string) => Promise<PersonAvailability[]>;
  /** The meeting being moved: its current time does not count (T-347). */
  except?: string;
}) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState<PersonAvailability[] | null>(null);
  // Whom that answer is about: someone just added is not "unknown" while theirs is on its way.
  const [asked, setAsked] = useState("");
  const [failed, setFailed] = useState(false);
  const ids = people.map((person) => person.userId).join(",");
  const dated = /^\d{4}-\d{2}-\d{2}$/.test(date) && !Number.isNaN(Date.parse(`${date}T00:00:00Z`));
  const civil = new Date(`${date}T00:00:00Z`);
  // Each time through the zone: on days the clocks change, 09:00 is not nine hours after midnight (BUG-297).
  const at = (minute: number) => zonedInstant(civil, minute, timeZone).getTime();
  const [hours, mins] = time.split(":").map(Number);
  const chosen = (hours ?? 0) * 60 + (mins ?? 0);
  const begins = dated ? at(chosen) : 0;
  const ends = begins + minutes * 60_000;
  const from = dated ? at(0) : 0;
  // The whole day, and the rest of a meeting that runs past midnight.
  const to = dated ? Math.max(zonedInstant(addDays(civil, 1), 0, timeZone).getTime(), ends) : 0;
  useEffect(() => {
    if (!ids || !dated) { setBusy([]); setAsked(ids); return; }
    let live = true;
    setFailed(false);
    void load(ids.split(","), new Date(from).toISOString(), new Date(to).toISOString(), except)
      .then((found) => { if (live) { setBusy(found); setAsked(ids); } }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; };
  }, [ids, dated, from, to, load, except]);
  const stateDuring = (userId: string, start: number, end: number): "busy" | "tentative" | "away" | "off" | "free" => {
    const overlapping = busy?.find((person) => person.userId === userId)?.busy
      .filter((item) => new Date(item.startAt).getTime() < end && new Date(item.endAt).getTime() > start) ?? [];
    // Out of office first, then busy, then tentative (T-349), then outside their work hours (T-485).
    return overlapping.some((item) => item.kind === 2) ? "away" : overlapping.some((item) => item.kind === 0) ? "busy"
      : overlapping.some((item) => item.kind === 1) ? "tentative" : overlapping.length > 0 ? "off" : "free";
  };
  const stateOf = (userId: string, slot: number) => stateDuring(userId, at(slot), at(slot) + SLOT * 60_000);
  const allFree = (slot: number) => people.every((person) => stateOf(person.userId, slot) === "free");
  // The meeting's own time, which may start between two half hours or lie outside the grid (BUG-298).
  const during = dated ? people.map((person) => stateDuring(person.userId, begins, ends)) : [];
  // Suggested times (T-856): the first starts from now on where everyone is free for the whole meeting, within the day shown.
  // Times that are night for someone whose zone is known come up only when there are no others (T-983).
  const answered = asked.split(",");
  const attendees = [...people.filter((person) => !person.self && answered.includes(person.userId))
    .map((person) => ({ label: person.label, timeZone: busy?.find((found) => found.userId === person.userId)?.timeZone ?? null })),
    ...outside.map((label) => ({ label, timeZone: null }))];
  const nightAt = (start: number) => attendeeTimes(attendees, new Date(start), minutes, timeZone).zones.some((zone) => zone.night);
  const free = busy === null || !dated ? [] : slots.filter((start) => start + minutes <= LAST_HOUR * 60
    && at(start) > Date.now()
    && slots.filter((slot) => slot >= start && slot < start + minutes).every(allFree));
  const byDay = free.filter((slot) => !nightAt(at(slot)));
  const suggested = (byDay.length > 0 ? byDay : free).slice(0, SUGGESTIONS);
  const suggestedRef = useRef({ suggested, chosen, onPick });
  suggestedRef.current = { suggested, chosen, onPick };
  // "Go to suggested time." Alt+Shift+S (Microsoft Support "Keyboard shortcuts for Microsoft Teams", "Meetings and Calls"): the next one.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (!(event.altKey && event.shiftKey && !event.ctrlKey && !event.metaKey && event.code === "KeyS")) return;
      const { suggested: options, chosen: now, onPick: pick } = suggestedRef.current;
      const next = options.find((slot) => slot > now) ?? options[0];
      if (next === undefined) return;
      event.preventDefault();
      pick(clock(next));
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  if (!dated || !time || people.length + outside.length === 0) return null;
  const times = attendeeTimes(attendees, new Date(begins), minutes, timeZone);
  const atNight = times.zones.filter((zone) => zone.night).flatMap((zone) => zone.names);
  const localTimes = <AttendeeTimes times={times} minutes={minutes} repeats={repeats} />;
  // Only people from outside: no schedules to show.
  if (people.length === 0) return <section className="bc-scheduler" aria-label={t("scheduler.title")}>{localTimes}</section>;
  return <section className="bc-scheduler" aria-label={t("scheduler.title")}>
    <h3>{t("scheduler.title")}</h3>
    {failed ? <p role="alert">{t("scheduler.failed")}</p> : busy === null ? <p className="bc-meeting-hint">{t("app.loading")}</p> : <>
      <div className="bc-scheduler-scroll">
        <table>
          <thead><tr><th scope="col"><span className="bc-visually-hidden">{t("scheduler.person")}</span></th>
            {slots.filter((slot) => slot % 60 === 0).map((slot) => <th key={slot} scope="col" colSpan={60 / SLOT}>{clock(slot)}</th>)}</tr></thead>
          <tbody>
            {people.map((person) => <tr key={person.userId}>
              <th scope="row"><PersonFace userId={person.userId} name={person.label} />{person.label}</th>
              {slots.map((slot) => {
                const state = stateOf(person.userId, slot);
                const inMeeting = at(slot) + SLOT * 60_000 > begins && at(slot) < ends;
                return <td key={slot} className={`is-${state}${inMeeting ? " is-chosen" : ""}`}
                  title={`${clock(slot)} · ${t(`scheduler.${state}`)}`}>
                  <button type="button" aria-label={t("scheduler.pick", { time: clock(slot), name: person.label, state: t(`scheduler.${state}`) })}
                    onClick={() => onPick(clock(slot))} />
                </td>;
              })}
            </tr>)}
          </tbody>
        </table>
      </div>
      <p className="bc-scheduler-legend">{(["busy", "tentative", "away", "off", "free"] as const).map((state) =>
        <span key={state}><i className={`is-${state}`} />{t(`scheduler.${state}`)}</span>)}</p>
      <p className="bc-scheduler-suggested">{t("scheduler.suggested")}{" "}
        {suggested.length === 0 ? <span>{t("scheduler.noSuggestion")}</span>
          : suggested.map((slot) => <button key={slot} type="button" aria-pressed={slot === chosen} title="Alt+Shift+S"
            onClick={() => onPick(clock(slot))}>{clock(slot)}</button>)}</p>
      <p className="bc-meeting-hint" role="status">{t(during.every((state) => state === "free") ? "scheduler.everyoneFree"
        : during.every((state) => state === "free" || state === "off") ? "scheduler.someoneOff" : "scheduler.someoneBusy")}
        {atNight.length > 0 && ` ${t("scheduler.nightFor", { names: atNight.join(", ") })}`}</p>
      {localTimes}
    </>}
  </section>;
}
