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
