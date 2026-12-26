import type { UserSettings } from "./api/types";
import { addDays, civilDayOf, zonedInstant } from "./modules/calendar/calendarDates";

// Dates and times are shown in the user's language and time zone (spec §0.2, lesson 12): never the server's.

export function browserTimeZone(): string {
  return Intl.DateTimeFormat().resolvedOptions().timeZone;
}

/** All IANA zones the browser knows (for the time-zone picker). */
export function timeZones(): string[] {
  const intl = Intl as typeof Intl & { supportedValuesOf?: (key: string) => string[] };
  return intl.supportedValuesOf ? intl.supportedValuesOf("timeZone") : [browserTimeZone()];
}

export function isKnownTimeZone(zone: string): boolean {
  try {
    new Intl.DateTimeFormat("en", { timeZone: zone });
    return true;
  } catch {
    return false;
  }
}

type ReaderClock = Pick<UserSettings, "timeZone" | "hourCycle">;

// The signed-in person's time zone and 12/24-hour clock, kept here by the session store. Guests have neither: the browser's.
let reader: ReaderClock = { timeZone: null, hourCycle: null };

export function setReaderClock(settings: ReaderClock | null): void {
  reader = { timeZone: settings?.timeZone ?? null, hourCycle: settings?.hourCycle ?? null };
}

export function readerTimeZone(): string {
  return reader.timeZone ?? browserTimeZone();
}

/** A date format in the reader's own time zone and clock. Use this, not `Intl.DateTimeFormat`, for anything a person reads. */
export function dateFormat(language: string | undefined, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat {
  return new Intl.DateTimeFormat(language, { timeZone: reader.timeZone ?? undefined, hourCycle: reader.hourCycle ?? undefined, ...options });
}

/** An instant as a datetime-local field's value ("2026-12-06T09:30"), on the reader's clock. */
export function localInput(date: Date): string {
  const parts = new Intl.DateTimeFormat("en-US", {
    timeZone: readerTimeZone(), hourCycle: "h23", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit",
  }).formatToParts(date);
  const part = (type: string) => parts.find((entry) => entry.type === type)?.value ?? "";
  return `${part("year").padStart(4, "0")}-${part("month")}-${part("day")}T${part("hour")}:${part("minute")}`;
}

/** The instant a datetime-local field's value means on the reader's clock; an invalid date for anything else. */
export function fromLocalInput(value: string): Date {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(value);
  if (!match) return new Date(NaN);
  const [year = 0, month = 0, day = 0, hour = 0, minute = 0] = match.slice(1).map(Number);
  return zonedInstant(new Date(Date.UTC(year, month - 1, day)), hour * 60 + minute, readerTimeZone());
}

/** The instant of a wall-clock time (minutes after midnight) so many days from the reader's today. */
export function readerTime(now: Date, days: number, minutes: number): Date {
  return zonedInstant(addDays(civilDayOf(now, readerTimeZone()), days), minutes, readerTimeZone());
}

/** The reader's day of the week, 0 for Sunday. */
export function readerWeekday(now: Date): number {
  return civilDayOf(now, readerTimeZone()).getUTCDay();
}

export function formatDateTime(date: Date, language: string, s: Pick<UserSettings, "timeZone" | "hourCycle">): string {
  return new Intl.DateTimeFormat(language, {
    dateStyle: "full",
    timeStyle: "short",
    timeZone: s.timeZone ?? undefined,
    hourCycle: s.hourCycle ?? undefined,
  }).format(date);
}

/** A date and time in few characters, for lists and hints, in the same language and time zone. */
export function formatShortDateTime(date: Date, language: string, s: Pick<UserSettings, "timeZone" | "hourCycle">): string {
  return new Intl.DateTimeFormat(language, {
    dateStyle: "short",
    timeStyle: "short",
    timeZone: s.timeZone ?? undefined,
    hourCycle: s.hourCycle ?? undefined,
  }).format(date);
}

/** When a message was written: the time alone today, with the day before it on other days (and the year when it is another one). */
export function formatMessageTime(date: Date, language: string, s: Pick<UserSettings, "timeZone" | "hourCycle">, now = new Date()): string {
  const zone = s.timeZone ?? undefined;
  const day = (at: Date) => new Intl.DateTimeFormat("en-CA", { timeZone: zone, dateStyle: "short" }).format(at);
  const sameDay = day(date) === day(now);
  const sameYear = day(date).slice(0, 4) === day(now).slice(0, 4);
  return new Intl.DateTimeFormat(language, {
    ...(sameDay ? {} : { day: "numeric", month: "short", ...(sameYear ? {} : { year: "numeric" }) }),
    hour: "numeric", minute: "2-digit", timeZone: zone, hourCycle: s.hourCycle ?? undefined,
  }).format(date);
}

/** When a chat last moved, for the narrow list: the time today, the day otherwise. */
export function formatListTime(date: Date, language: string, s: Pick<UserSettings, "timeZone" | "hourCycle">, now = new Date()): string {
  const zone = s.timeZone ?? undefined;
  const day = (at: Date) => new Intl.DateTimeFormat("en-CA", { timeZone: zone, dateStyle: "short" }).format(at);
  if (day(date) === day(now)) return formatMessageTime(date, language, s, now);
  return new Intl.DateTimeFormat(language, { day: "numeric", month: "numeric", ...(day(date).slice(0, 4) === day(now).slice(0, 4) ? {} : { year: "2-digit" }), timeZone: zone }).format(date);
}

/** Localised weekday name, 0 = Sunday (2023-01-01 was a Sunday). */
export function weekdayName(day: number, language: string): string {
  return new Intl.DateTimeFormat(language, { weekday: "long", timeZone: "UTC" }).format(new Date(Date.UTC(2023, 0, 1 + day)));
}

/** The locale's first day of the week (0 = Sunday), from Intl.Locale week info where the browser has it. */
export function localeWeekStart(language: string): number {
  const loc = new Intl.Locale(language) as Intl.Locale & {
    getWeekInfo?: () => { firstDay: number };
    weekInfo?: { firstDay: number };
  };
  const info = loc.getWeekInfo?.() ?? loc.weekInfo;
  return info ? info.firstDay % 7 : 1;
}
