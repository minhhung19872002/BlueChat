import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { PersonFace } from "../../presence/PersonPhoto";
import { meetingsApi, type PersonAvailability } from "../../api/meetings";
import { zonedInstant } from "./calendarDates";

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
 * Time outside someone's work hours (T-485) is greyed and does not count as free.
 */
export function Scheduler({ date, timeZone, time, minutes, people, onPick, load = meetingsApi.availability, except }: {
  date: string; timeZone: string; time: string; minutes: number;
  people: { userId: string; label: string }[]; onPick: (time: string) => void;
  /** Where availability comes from (the preview page gives sample data). */
  load?: (userIds: string[], from: string, to: string, except?: string) => Promise<PersonAvailability[]>;
  /** The meeting being moved: its current time does not count (T-347). */
  except?: string;
}) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState<PersonAvailability[] | null>(null);
  const [failed, setFailed] = useState(false);
  const ids = people.map((person) => person.userId).join(",");
  const dayStart = zonedInstant(new Date(`${date}T00:00:00Z`), 0, timeZone);
  useEffect(() => {
    if (!ids || !/^\d{4}-\d{2}-\d{2}$/.test(date)) { setBusy([]); return; }
    let live = true;
    setFailed(false);
    const from = zonedInstant(new Date(`${date}T00:00:00Z`), 0, timeZone);
    void load(ids.split(","), from.toISOString(), new Date(from.getTime() + 24 * 3_600_000).toISOString(), except)
      .then((found) => { if (live) setBusy(found); }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; };
  }, [ids, date, timeZone, load, except]);
  const [hours, mins] = time.split(":").map(Number);
  const chosen = (hours ?? 0) * 60 + (mins ?? 0);
  const stateOf = (userId: string, slot: number): "busy" | "tentative" | "away" | "off" | "free" => {
    const start = dayStart.getTime() + slot * 60_000;
    const end = start + SLOT * 60_000;
    const overlapping = busy?.find((person) => person.userId === userId)?.busy
      .filter((item) => new Date(item.startAt).getTime() < end && new Date(item.endAt).getTime() > start) ?? [];
    // Out of office first, then busy, then tentative (T-349), then outside their work hours (T-485).
    return overlapping.some((item) => item.kind === 2) ? "away" : overlapping.some((item) => item.kind === 0) ? "busy"
      : overlapping.some((item) => item.kind === 1) ? "tentative" : overlapping.length > 0 ? "off" : "free";
  };
  const allFree = (slot: number) => people.every((person) => stateOf(person.userId, slot) === "free");
  const meetingSlots = slots.filter((slot) => slot >= chosen && slot < chosen + minutes);
  // Suggested times (T-856): the first starts from now on where everyone is free for the whole meeting, within the day shown.
  const suggested = busy === null ? [] : slots.filter((start) => start + minutes <= LAST_HOUR * 60
    && dayStart.getTime() + start * 60_000 > Date.now()
    && slots.filter((slot) => slot >= start && slot < start + minutes).every(allFree)).slice(0, SUGGESTIONS);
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
  if (people.length === 0) return null;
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
                const inMeeting = slot >= chosen && slot < chosen + minutes;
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
      <p className="bc-scheduler-legend"><span className="is-busy" /> {t("scheduler.busy")} <span className="is-tentative" /> {t("scheduler.tentative")}
        <span className="is-away" /> {t("scheduler.away")} <span className="is-off" /> {t("scheduler.off")}
        <span className="is-free" /> {t("scheduler.free")}</p>
      <p className="bc-scheduler-suggested">{t("scheduler.suggested")}{" "}
        {suggested.length === 0 ? <span>{t("scheduler.noSuggestion")}</span>
          : suggested.map((slot) => <button key={slot} type="button" aria-pressed={slot === chosen} title="Alt+Shift+S"
            onClick={() => onPick(clock(slot))}>{clock(slot)}</button>)}</p>
      <p className="bc-meeting-hint" role="status">{t(meetingSlots.every(allFree) ? "scheduler.everyoneFree"
        : meetingSlots.every((slot) => people.every((person) => ["free", "off"].includes(stateOf(person.userId, slot)))) ? "scheduler.someoneOff"
        : "scheduler.someoneBusy")}</p>
    </>}
  </section>;
}
