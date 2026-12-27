import { dateTimeFormat } from "../../dateFormats";
/** Calendar arithmetic uses civil dates represented at UTC midnight, avoiding DST-length days. */
export function civilToday(now: Date, timeZone: string | null): Date {
  const parts = dateTimeFormat("en-US", { timeZone: timeZone ?? undefined, year: "numeric", month: "numeric", day: "numeric" }).formatToParts(now);
  const part = (type: string) => Number(parts.find((entry) => entry.type === type)?.value);
  return new Date(Date.UTC(part("year"), part("month") - 1, part("day")));
}

export function addDays(day: Date, amount: number): Date {
  return new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), day.getUTCDate() + amount));
}

export function startOfWeek(day: Date, firstDay: number): Date {
  return addDays(day, -((day.getUTCDay() - firstDay + 7) % 7));
}

/** The same day of the month `amount` months away, or that month's last day when it is shorter (31 Jan + 1 → 28/29 Feb). */
export function addMonths(day: Date, amount: number): Date {
  const first = new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth() + amount, 1));
  const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate();
  return new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth(), Math.min(day.getUTCDate(), last)));
}

/** The weeks a month view shows: from the week of the 1st to the week of the last day (4 to 6 weeks). */
export function monthGrid(day: Date, firstDay: number): Date[] {
  const first = new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), 1));
  const last = new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth() + 1, 0));
  const start = startOfWeek(first, firstDay);
  const end = addDays(startOfWeek(last, firstDay), 7);
  const days: Date[] = [];
  for (let d = start; d.getTime() < end.getTime(); d = addDays(d, 1)) days.push(d);
  return days;
}

/** Whether a civil day is among these work days (bits, Sunday bit 0). */
export function isWorkday(day: Date, workDays: number): boolean {
  return (workDays & (1 << day.getUTCDay())) !== 0;
}

export function sameDay(a: Date, b: Date): boolean {
  return a.getTime() === b.getTime();
}

/** Minutes the zone is ahead of UTC at that instant (DST included). */
function offsetMinutes(instant: number, timeZone: string): number {
  const parts = dateTimeFormat("en-US", {
    timeZone, hourCycle: "h23", year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric", second: "numeric",
  }).formatToParts(new Date(instant));
  const part = (type: string) => Number(parts.find((entry) => entry.type === type)?.value);
  const asUtc = Date.UTC(part("year"), part("month") - 1, part("day"), part("hour") % 24, part("minute"), part("second"));
  return Math.round((asUtc - Math.floor(instant / 1000) * 1000) / 60_000);
}

/**
 * The instant a wall-clock time (a civil day at UTC midnight plus minutes into it) happens in a time zone. Twice through
 * the offset, so a day that starts or ends a DST period comes out right.
 */
export function zonedInstant(civilDay: Date, minutes: number, timeZone: string): Date {
  const wall = civilDay.getTime() + minutes * 60_000;
  let guess = wall - offsetMinutes(wall, timeZone) * 60_000;
  guess = wall - offsetMinutes(guess, timeZone) * 60_000;
  return new Date(guess);
}

/** The civil day (at UTC midnight) an instant falls on in a time zone. */
export function civilDayOf(instant: Date, timeZone: string): Date {
  return civilToday(instant, timeZone);
}

/** The wall-clock time of an instant in a time zone, in minutes after midnight. */
export function minuteOfDay(instant: Date, timeZone: string): number {
  return (((instant.getTime() / 60_000 + offsetMinutes(instant.getTime(), timeZone)) % 1440) + 1440) % 1440;
}

/** The start a new event is offered, in minutes after midnight: the usual one, or on a day where it has gone by, the next half hour. */
export function offeredStart(day: Date, usual: number, timeZone: string, now = new Date()): number {
  if (!sameDay(day, civilDayOf(now, timeZone)) || zonedInstant(day, usual, timeZone) > now) return usual;
  for (let minutes = 0; minutes < 24 * 60; minutes += 30) if (zonedInstant(day, minutes, timeZone) > now) return minutes;
  return 24 * 60 - 30;
}

export function clockValue(minutes: number): string {
  return `${String(Math.floor(minutes / 60)).padStart(2, "0")}:${String(minutes % 60).padStart(2, "0")}`;
}
