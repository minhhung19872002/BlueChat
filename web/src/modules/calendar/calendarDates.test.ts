import { describe, expect, it } from "vitest";
import { addDays, civilToday, startOfWeek } from "./calendarDates";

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
});
