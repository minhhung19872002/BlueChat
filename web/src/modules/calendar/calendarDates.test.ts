import { describe, expect, it } from "vitest";
import { addDays, civilDayOf, civilToday, startOfWeek, zonedInstant } from "./calendarDates";

const iso = (date: Date) => date.toISOString().slice(0, 10);

describe("civil calendar dates", () => {
  it("chooses today in the user's time zone at a UTC date boundary", () => {
    const now = new Date("2026-01-01T01:00:00Z");
    expect(iso(civilToday(now, "Asia/Ho_Chi_Minh"))).toBe("2026-01-01");
    expect(iso(civilToday(now, "America/Los_Angeles"))).toBe("2025-12-31");
  });

  it("moves by calendar days across month, year, and DST boundaries", () => {
    expect(iso(addDays(new Date("2026-01-01T00:00:00Z"), -1))).toBe("2025-12-31");
    expect(iso(addDays(new Date("2026-03-08T00:00:00Z"), 1))).toBe("2026-03-09");
    expect(iso(addDays(new Date("2028-02-28T00:00:00Z"), 1))).toBe("2028-02-29");
  });

  it("uses the configured first day of the week", () => {
    const date = new Date("2026-11-29T00:00:00Z");
    expect(iso(startOfWeek(date, 0))).toBe("2026-11-29");
    expect(iso(startOfWeek(date, 1))).toBe("2026-11-23");
    expect(iso(startOfWeek(date, 6))).toBe("2026-11-28");
  });

  it("turns a wall-clock time in a zone into the instant, also on DST days", () => {
    const day = (iso: string) => new Date(`${iso}T00:00:00Z`);
    expect(zonedInstant(day("2026-11-30"), 9 * 60, "Asia/Ho_Chi_Minh").toISOString()).toBe("2026-11-30T02:00:00.000Z");
    // New York: 8 March 2026 starts DST at 02:00 (UTC−5 → UTC−4); 1 November ends it.
    expect(zonedInstant(day("2026-03-08"), 0, "America/New_York").toISOString()).toBe("2026-03-08T05:00:00.000Z");
    expect(zonedInstant(day("2026-03-08"), 9 * 60, "America/New_York").toISOString()).toBe("2026-03-08T13:00:00.000Z");
    expect(zonedInstant(day("2026-11-01"), 9 * 60, "America/New_York").toISOString()).toBe("2026-11-01T14:00:00.000Z");
    expect(civilDayOf(new Date("2026-11-30T20:00:00Z"), "Asia/Ho_Chi_Minh").toISOString().slice(0, 10)).toBe("2026-12-01");
  });
});
