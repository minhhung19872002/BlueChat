import { describe, expect, it } from "vitest";
import { createInstance } from "i18next";
import { daysOf, spanText } from "./wholeDays";

const i18n = createInstance();
await i18n.init({ lng: "en", resources: { en: { translation: { calendar: { allDay: "All day", allDayRange: "All day, {{days}}" } } } } });
const iso = (day: Date) => day.toISOString().slice(0, 10);

describe("whole days (T-1008)", () => {
  // 24 to 26 December, made in Hanoi.
  const trip = { startAt: "2026-12-23T17:00:00Z", endAt: "2026-12-26T17:00:00Z", allDay: true, timeZone: "Asia/Ho_Chi_Minh" };

  it("are the same dates for someone in another time zone", () => {
    for (const zone of ["Asia/Ho_Chi_Minh", "America/Los_Angeles", "Pacific/Auckland"]) {
      const { first, last } = daysOf(trip, zone);
      expect([iso(first), iso(last)]).toEqual(["2026-12-24", "2026-12-26"]);
    }
    const { first } = daysOf({ ...trip, allDay: false }, "America/Los_Angeles");
    expect(iso(first)).toBe("2026-12-23");
  });

  it("say their dates when there are several, and a time otherwise", () => {
    expect(spanText(trip, "UTC", "en-GB", i18n.t)).toMatch(/^All day, 24\s?[–-]\s?26 Dec$/);
    expect(spanText({ ...trip, endAt: "2026-12-24T17:00:00Z" }, "UTC", "en-GB", i18n.t)).toBe("All day");
    expect(spanText({ startAt: "2026-12-24T07:00:00Z", endAt: "2026-12-24T08:00:00Z" }, "Asia/Ho_Chi_Minh", "en-GB", i18n.t)).toBe("14:00 – 15:00");
  });
});
