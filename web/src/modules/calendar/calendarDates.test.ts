import { describe, expect, it } from "vitest";
import { addDays, addMonths, civilDayOf, civilToday, clockValue, monthGrid, offeredStart, startOfWeek, zonedInstant } from "./calendarDates";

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

  it("moves by months keeping the day, or the month's last day when it is shorter", () => {
    expect(iso(addMonths(new Date("2026-01-31T00:00:00Z"), 1))).toBe("2026-02-28");
    expect(iso(addMonths(new Date("2028-01-31T00:00:00Z"), 1))).toBe("2028-02-29");
    expect(iso(addMonths(new Date("2026-03-15T00:00:00Z"), -3))).toBe("2025-12-15");
  });

  it("lays a month out in whole weeks from the chosen first day", () => {
    const december = monthGrid(new Date("2026-12-17T00:00:00Z"), 1); // weeks start on Monday
    expect(iso(december[0]!)).toBe("2026-11-30");
    expect(iso(december[december.length - 1]!)).toBe("2027-01-03");
    expect(december).toHaveLength(35);
    expect(monthGrid(new Date("2026-02-10T00:00:00Z"), 0)).toHaveLength(28); // February 2026 starts on a Sunday
    expect(monthGrid(new Date("2026-08-10T00:00:00Z"), 1)).toHaveLength(42); // six weeks
  });

  it("offers the usual start, or the next half hour once it has gone by today (BUG-323)", () => {
    const day = new Date("2026-12-26T00:00:00Z");
    const offered = (now: string, on = day) => clockValue(offeredStart(on, 9 * 60, "Asia/Ho_Chi_Minh", new Date(now)));
    expect(offered("2026-12-26T01:00:00Z")).toBe("09:00"); // eight in the morning there
    expect(offered("2026-12-26T07:10:00Z")).toBe("14:30");
    expect(offered("2026-12-26T07:30:00Z")).toBe("15:00");
    expect(offered("2026-12-26T16:45:00Z")).toBe("23:30"); // nothing later is left today
    expect(offered("2026-12-26T07:10:00Z", new Date("2026-12-27T00:00:00Z"))).toBe("09:00");
  });
});
