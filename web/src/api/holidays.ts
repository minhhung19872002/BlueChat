import { request } from "./client";

/** One of the organisation's holidays (T-857): on `date` (yyyy-mm-dd), or on its month and day every year. */
export interface Holiday { id: string; name: string; date: string; yearly: boolean }

export const holidaysApi = {
  list: () => request<Holiday[]>("GET", "/api/v1/holidays"),
  add: (name: string, date: string, yearly: boolean) => request<Holiday>("POST", "/api/v1/admin/holidays", { name, date, yearly }),
  remove: async (id: string) => { await request<unknown>("DELETE", `/api/v1/admin/holidays/${id}`); },
};

/** The names of the holidays on a civil day (UTC midnight, as in the calendar). A yearly one counts from its first year on. */
export function holidaysOn(holidays: readonly Holiday[] | undefined, day: Date): string[] {
  if (!holidays?.length) return [];
  const iso = day.toISOString().slice(0, 10);
  return holidays.filter((h) => h.date === iso || (h.yearly && h.date.slice(5) === iso.slice(5) && h.date <= iso)).map((h) => h.name);
}
