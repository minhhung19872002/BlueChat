import type { UserSettings } from "./api/types";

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
