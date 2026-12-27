import type { TFunction } from "i18next";
import { dateTimeFormat } from "../../dateFormats";
import { addDays, civilDayOf, zonedInstant } from "./calendarDates";

/** RFC 5545 weekday codes, from Monday (its weeks start there). */
export const WEEKDAYS = ["MO", "TU", "WE", "TH", "FR", "SA", "SU"] as const;
export type Weekday = (typeof WEEKDAYS)[number];
export const weekdayOf = (day: Date): Weekday => WEEKDAYS[(day.getUTCDay() + 6) % 7]!;

const WORKDAYS = "MO,TU,WE,TH,FR";

/** Repeat choices (T-141, T-979) as RRULEs (RFC 5545), without their end. "Custom" is a {@link Cadence}. */
export const REPEATS: Record<string, (day: Date) => string | null> = {
  none: () => null,
  daily: () => "FREQ=DAILY",
  weekdays: () => `FREQ=DAILY;BYDAY=${WORKDAYS}`,
  weekly: (day) => `FREQ=WEEKLY;BYDAY=${weekdayOf(day)}`,
  biweekly: (day) => `FREQ=WEEKLY;INTERVAL=2;BYDAY=${weekdayOf(day)}`,
  monthly: () => "FREQ=MONTHLY",
  yearly: () => "FREQ=YEARLY",
};

export const UNITS = ["DAILY", "WEEKLY", "MONTHLY", "YEARLY"] as const;
export type Unit = (typeof UNITS)[number];

/** Which day of its month a monthly or yearly repeat keeps: the date, its weekday counted from the month's start, or the month's last such weekday. */
export type MonthDay = "date" | "nth" | "last";

/** A custom repeat: every so many days, weeks, months or years; for weeks, on these days (none chosen yet: the start's). */
export interface Cadence { unit: Unit; every: number; days: Weekday[] | null; on?: MonthDay }

const monthLength = (day: Date) => new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth() + 1, 0)).getUTCDate();

/** What a day can be in its month. A fifth weekday is only offered as the last one, as not every month has five. */
export const monthDaysOf = (day: Date): MonthDay[] =>
  ["date", ...(day.getUTCDate() <= 28 ? ["nth" as const] : []), ...(day.getUTCDate() > monthLength(day) - 7 ? ["last" as const] : [])];

/** The choice that holds for a day: "the last Friday" on a day that is not becomes "the second Friday", and the other way round. */
export function monthDayFor(on: MonthDay | undefined, day: Date): MonthDay {
  const offered = monthDaysOf(day);
  return !on || on === "date" ? "date" : offered.includes(on) ? on : offered.find((choice) => choice !== "date")!;
}

export function cadenceRule({ unit, every, days, on: monthDay }: Cadence, start: Date): string {
  const rule = every > 1 ? `FREQ=${unit};INTERVAL=${every}` : `FREQ=${unit}`;
  if (unit === "MONTHLY" || unit === "YEARLY") {
    const kept = monthDayFor(monthDay, start);
    if (kept === "date") return rule;
    const nth = kept === "last" ? -1 : Math.ceil(start.getUTCDate() / 7);
    return `${rule};BYDAY=${nth}${weekdayOf(start)}${unit === "YEARLY" ? `;BYMONTH=${start.getUTCMonth() + 1}` : ""}`;
  }
  const on = WEEKDAYS.filter((day) => days?.includes(day));
  return unit === "WEEKLY" ? `${rule};BYDAY=${on.length > 0 ? on.join(",") : weekdayOf(start)}` : rule;
}

/** How a series ends: never, after some meetings (COUNT, at most 999 as the server takes) or on a day (UNTIL, the end of that day in the zone, in UTC). */
export type RepeatEnd = { kind: "never" } | { kind: "count"; count: number } | { kind: "until"; day: string };

export function withEnd(rule: string | null, end: RepeatEnd, timeZone: string): string | null {
  if (rule === null || end.kind === "never") return rule;
  if (end.kind === "count") return `${rule};COUNT=${Math.min(999, Math.max(1, Math.round(end.count)))}`;
  const last = zonedInstant(new Date(`${end.day}T00:00:00Z`), 24 * 60 - 1, timeZone);
  return `${rule};UNTIL=${last.toISOString().replace(/[-:]/g, "").slice(0, 15)}Z`;
}

const partsOf = (rule: string) => Object.fromEntries(rule.split(";").map((part) => part.split("=") as [string, string])) as Record<string, string | undefined>;

/** The day a rule's UNTIL falls on in the meeting's zone. */
function untilDay(until: string, timeZone: string): Date {
  const [, y, m, d, time] = /^(\d{4})(\d{2})(\d{2})(?:T(\d{6})Z)?$/.exec(until) ?? [];
  return time ? civilDayOf(new Date(`${y}-${m}-${d}T${time.slice(0, 2)}:${time.slice(2, 4)}:${time.slice(4)}Z`), timeZone) : new Date(`${y}-${m}-${d}T00:00:00Z`);
}

/** What the custom form starts with for a series that already repeats: its unit, interval, days and end. */
export function customFrom(rule: string, timeZone: string): { cadence: Cadence; end: RepeatEnd } {
  const parts = partsOf(rule);
  const named = (parts.BYDAY ?? "").split(",").filter((day): day is Weekday => (WEEKDAYS as readonly string[]).includes(day));
  const every = Number(parts.INTERVAL ?? 1);
  // "Every weekday" is a daily rule; in the form it is every week on those days.
  const weekly = parts.FREQ === "WEEKLY" || (parts.FREQ === "DAILY" && named.length > 0 && every === 1);
  const nth = /^(-1|[1-4])[A-Z]{2}$/.exec(parts.BYDAY ?? "")?.[1];
  return {
    cadence: { unit: weekly ? "WEEKLY" : parts.FREQ as Unit, every, days: weekly && named.length > 0 ? named : null, ...(nth ? { on: nth === "-1" ? "last" : "nth" } : {}) },
    end: parts.COUNT ? { kind: "count", count: Number(parts.COUNT) } : parts.UNTIL ? { kind: "until", day: untilDay(parts.UNTIL, timeZone).toISOString().slice(0, 10) } : { kind: "never" },
  };
}

/** The day of the first meeting: the day chosen, or the next one the rule meets on when its weekdays leave that day out (as the server does). */
export function firstDayOf(rule: string | null, start: Date): Date {
  const parts = partsOf(rule ?? "");
  const days = parts.BYDAY?.split(",");
  if (!days || (parts.FREQ !== "DAILY" && parts.FREQ !== "WEEKLY")) return start;
  const every = Number(parts.INTERVAL ?? 1);
  const intoWeek = (start.getUTCDay() + 6) % 7;
  for (let i = 0; i < 7 * every + 7; i++) {
    const day = addDays(start, i);
    if (days.includes(weekdayOf(day)) && (parts.FREQ === "DAILY" ? i : Math.floor((intoWeek + i) / 7)) % every === 0) return day;
  }
  return start;
}

/** The pieces of a rule and the words for its days. */
function reading(rule: string, language: string) {
  const parts = partsOf(rule);
  const date = (day: Date, options: Intl.DateTimeFormatOptions) => dateTimeFormat(language, { ...options, timeZone: "UTC" }).format(day);
  // 1 January 2024 was a Monday.
  const weekday = (code: string) => date(new Date(Date.UTC(2024, 0, 1 + WEEKDAYS.indexOf(code as Weekday))), { weekday: "long" });
  const list = (items: string[], type: "conjunction" | "disjunction" = "conjunction") => new Intl.ListFormat(language, { type }).format(items);
  const byDay = (parts.BYDAY?.split(",") ?? []).map((token) => ({ nth: token.slice(0, -2), day: token.slice(-2) }))
    .sort((a, b) => WEEKDAYS.indexOf(a.day as Weekday) - WEEKDAYS.indexOf(b.day as Weekday));
  return { parts, date, weekday, list, byDay, codes: byDay.map((d) => d.day).join(",") };
}

/** The day of a monthly or yearly rule in words: "the second Tuesday", "day 12", "March 1". */
export function describeDay(rule: string, start: Date, t: TFunction, language: string): string {
  const { parts, date, weekday, list, byDay, codes } = reading(rule, language);
  const plain = byDay.every((d) => d.nth === "");
  const yearly = parts.FREQ === "YEARLY";
  const month = Number(parts.BYMONTH ?? start.getUTCMonth() + 1);
  const nthOf = (nth: string, day: string) => t("meeting.nthDay", { nth: t(`meeting.nth_${nth}`), day });
  let on: string;
  if (byDay.length > 0) {
    const each = byDay.map((d) => d.nth === "" ? t("meeting.everyNamed", { day: weekday(d.day) }) : nthOf(d.nth, weekday(d.day)));
    on = !parts.BYSETPOS ? list(each)
      : !plain ? t("meeting.nthOfThese", { nth: t(`meeting.nth_${parts.BYSETPOS}`), days: list(each, "disjunction") })
        : nthOf(parts.BYSETPOS, codes === WORKDAYS ? t("meeting.aWeekday") : codes === "SA,SU" ? t("meeting.aWeekendDay") : byDay.length === 7 ? t("meeting.aDay")
          : list(byDay.map((d) => weekday(d.day)), "disjunction"));
  } else if (parts.BYMONTHDAY === "-1") on = t("meeting.lastDay");
  else {
    const day = Number(parts.BYMONTHDAY ?? start.getUTCDate());
    on = yearly ? date(new Date(Date.UTC(2024, month - 1, day)), { day: "numeric", month: "long" }) : t("meeting.dayOfMonth", { day });
  }
  if (yearly && (byDay.length > 0 || parts.BYMONTHDAY === "-1")) on = t("meeting.ofMonth", { on, month: date(new Date(Date.UTC(2024, month - 1, 1)), { month: "long" }) });
  return on;
}

/**
 * A series' rule in words (T-979), whatever the rule: "Every 2 weeks on Monday and Thursday, until 30 June 2027". <paramref>start</paramref>
 * is a day the series meets, in its own zone: a rule without a day means that one.
 */
export function describeRepeat(rule: string, start: Date, timeZone: string, t: TFunction, language: string): string {
  const { parts, date, weekday, list, byDay, codes } = reading(rule, language);
  const n = Number(parts.INTERVAL ?? 1);

  let words: string;
  if (parts.FREQ === "DAILY" || parts.FREQ === "WEEKLY") {
    if (n === 1 && codes === WORKDAYS) words = t("meeting.repeat_weekdays");
    else if (parts.FREQ === "DAILY" && (byDay.length === 0 || n > 1))
      words = byDay.length === 0 ? t("meeting.everyDays", { n }) : t("meeting.everyDaysOnly", { n, days: list(byDay.map((d) => weekday(d.day))) });
    else words = t("meeting.everyWeeks", { n, days: list(byDay.length === 0 ? [weekday(weekdayOf(start))] : byDay.map((d) => weekday(d.day))) });
  } else {
    words = t(parts.FREQ === "YEARLY" ? "meeting.everyYears" : "meeting.everyMonths", { n, on: describeDay(rule, start, t, language) });
  }
  if (parts.COUNT) return t("meeting.repeatForTimes", { pattern: words, count: Number(parts.COUNT) });
  if (parts.UNTIL) return t("meeting.repeatUntilDay", { pattern: words, date: date(untilDay(parts.UNTIL, timeZone), { dateStyle: "medium" }) });
  return words;
}
