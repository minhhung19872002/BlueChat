import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { isKnownTimeZone } from "../../format";
import { useSession } from "../../store/session";

/** From 22:00 to 07:00 counts as night: hardly anyone means to invite people then. */
const NIGHT_FROM = 22 * 60;
const NIGHT_TO = 7 * 60;

export interface Attendee { label: string; timeZone: string | null }
export interface ZoneTimes { zone: string; names: string[]; start: Date; otherTime: boolean; otherDay: boolean; night: boolean }

/** What the clock and the calendar show in a zone at an instant, daylight saving included. */
function wall(instant: Date, timeZone: string): { day: string; minute: number } {
  const parts = dateTimeFormat("en-US", { timeZone, hourCycle: "h23", year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric" }).formatToParts(instant);
  const part = (type: string) => parts.find((entry) => entry.type === type)?.value ?? "";
  return { day: `${part("year")}-${part("month")}-${part("day")}`, minute: (Number(part("hour")) % 24) * 60 + Number(part("minute")) };
}

/**
 * The attendees by time zone with their own time for the meeting, and those whose zone is not known. Nothing when everyone's clock
 * shows what the organiser's does: then there is nothing to tell.
 */
export function attendeeTimes(attendees: Attendee[], start: Date, minutes: number, timeZone: string): { zones: ZoneTimes[]; unknown: string[] } {
  const mine = wall(start, timeZone);
  const zones = new Map<string, ZoneTimes>();
  const unknown: string[] = [];
  for (const { label, timeZone: zone } of attendees) {
    if (!zone || !isKnownTimeZone(zone)) { unknown.push(label); continue; }
    const seen = zones.get(zone);
    if (seen) { seen.names.push(label); continue; }
    const theirs = wall(start, zone);
    zones.set(zone, { zone, names: [label], start, otherDay: theirs.day !== mine.day, otherTime: theirs.day !== mine.day || theirs.minute !== mine.minute,
      night: theirs.minute >= NIGHT_FROM || theirs.minute < NIGHT_TO || theirs.minute + minutes > NIGHT_FROM });
  }
  const all = [...zones.values()];
  return { zones: all.some((entry) => entry.otherTime) ? all : [], unknown };
}

/**
 * The chosen time as each attendee's clock shows it (T-983). Microsoft Support "Schedule a meeting in Microsoft Teams" (read 2026-12-26):
 * "With Scheduler, view other attendees' time zones, schedules, and availability during different timeslots." A zone nobody told us is
 * said to be unknown, not guessed (docs/00 D145).
 */
export function AttendeeTimes({ times, minutes, repeats }: { times: ReturnType<typeof attendeeTimes>; minutes: number; repeats?: boolean }) {
  const { t, i18n } = useTranslation();
  const hourCycle = useSession((state) => state.settings.hourCycle) ?? undefined;
  const { zones, unknown } = times;
  if (zones.length === 0 && unknown.length === 0) return null;
  return <div className="bc-attendee-times">
    <h4 id="bc-attendee-times">{t("scheduler.localTimes")}</h4>
    <ul aria-labelledby="bc-attendee-times">
      {zones.map(({ zone, names, start, otherDay, night }) => {
        const clock = dateTimeFormat(i18n.language, { timeZone: zone, hour: "2-digit", minute: "2-digit", hourCycle });
        const day = dateTimeFormat(i18n.language, { timeZone: zone, weekday: "short", day: "numeric", month: "short" });
        const offset = dateTimeFormat("en", { timeZone: zone, timeZoneName: "shortOffset" }).formatToParts(start).find((part) => part.type === "timeZoneName")?.value;
        return <li key={zone}>
          <span>{names.join(", ")}: </span>
          <strong>{clock.format(start)}–{clock.format(new Date(start.getTime() + minutes * 60_000))}{otherDay && `, ${day.format(start)}`}</strong>
          {night && <> <span className="bc-attendee-night">{t("scheduler.night")}</span></>}
          <span className="bc-attendee-zone"> {zone} ({offset})</span>
        </li>;
      })}
      {unknown.length > 0 && <li>{t("scheduler.zoneUnknown", { names: unknown.join(", ") })}</li>}
    </ul>
    {repeats && zones.length > 0 && <p className="bc-meeting-hint">{t("scheduler.localTimesFirst")}</p>}
  </div>;
}
