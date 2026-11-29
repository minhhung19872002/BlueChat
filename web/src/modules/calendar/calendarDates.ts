/** Calendar arithmetic uses civil dates represented at UTC midnight, avoiding DST-length days. */
export function civilToday(now: Date, timeZone: string | null): Date {
  const parts = new Intl.DateTimeFormat("en-US", { timeZone: timeZone ?? undefined, year: "numeric", month: "numeric", day: "numeric" }).formatToParts(now);
  const part = (type: string) => Number(parts.find((entry) => entry.type === type)?.value);
  return new Date(Date.UTC(part("year"), part("month") - 1, part("day")));
}

export function addDays(day: Date, amount: number): Date {
  return new Date(Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), day.getUTCDate() + amount));
}

export function startOfWeek(day: Date, firstDay: number): Date {
  return addDays(day, -((day.getUTCDay() - firstDay + 7) % 7));
}

export function sameDay(a: Date, b: Date): boolean {
  return a.getTime() === b.getTime();
}
