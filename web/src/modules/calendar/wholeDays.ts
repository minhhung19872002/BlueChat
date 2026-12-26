import type { TFunction } from "i18next";
import { dateTimeFormat } from "../../dateFormats";
import { addDays, civilDayOf, sameDay } from "./calendarDates";

/** Something in a calendar: at a time, or for whole days (T-1008), which are the same dates for everyone, whatever their time zone. */
export interface Spanned { startAt: string; endAt: string; allDay?: boolean; timeZone?: string | null }

/** The first and last civil day it takes: a timed one as I see it, whole days as they are where it was made. */
export function daysOf(e: Spanned, timeZone: string): { first: Date; last: Date } {
  const zone = (e.allDay && e.timeZone) || timeZone;
  return { first: civilDayOf(new Date(e.startAt), zone), last: civilDayOf(new Date(new Date(e.endAt).getTime() - 1), zone) };
}

export const lengthInDays = (first: Date, last: Date) => Math.round((last.getTime() - first.getTime()) / 86_400_000) + 1;
export const lastOf = (first: Date, days: number) => addDays(first, days - 1);

/** "14:00 – 15:00", "All day", or "All day, 24 – 26 Dec". */
export function spanText(e: Spanned, timeZone: string, language: string, t: TFunction): string {
  if (!e.allDay) {
    const clock = dateTimeFormat(language, { timeZone, hour: "2-digit", minute: "2-digit" });
    return `${clock.format(new Date(e.startAt))} – ${clock.format(new Date(e.endAt))}`;
  }
  const { first, last } = daysOf(e, timeZone);
  return sameDay(first, last) ? t("calendar.allDay") : t("calendar.allDayRange", { days: datesText(e, timeZone, language) });
}

/** The dates of whole days: "24 Dec" or "24 – 26 Dec". */
export function datesText(e: Spanned, timeZone: string, language: string, format: Intl.DateTimeFormatOptions = { day: "numeric", month: "short" }): string {
  const { first, last } = daysOf(e, timeZone);
  const dates = dateTimeFormat(language, { ...format, timeZone: "UTC" });
  return sameDay(first, last) ? dates.format(first) : dates.formatRange(first, last);
}
