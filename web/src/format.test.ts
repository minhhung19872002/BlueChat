import { describe, expect, it } from "vitest";
import { formatDateTime, formatListTime, formatMessageTime, isKnownTimeZone, weekdayName } from "./format";

describe("format", () => {
  const instant = new Date(Date.UTC(2026, 10, 25, 1, 30));

  it("uses the chosen time zone, not the device's", () => {
    expect(formatDateTime(instant, "en", { timeZone: "Asia/Ho_Chi_Minh", hourCycle: "h23" })).toContain("08:30");
    expect(formatDateTime(instant, "en", { timeZone: "America/New_York", hourCycle: "h23" })).toContain("20:30");
  });

  it("follows the chosen hour cycle", () => {
    expect(formatDateTime(instant, "en", { timeZone: "UTC", hourCycle: "h12" })).toMatch(/1:30\s?AM/);
    expect(formatDateTime(instant, "en", { timeZone: "UTC", hourCycle: "h23" })).toContain("01:30");
  });

  it("a message shows its time alone today and its day before that, in the reader's time zone (BUG-315)", () => {
    const now = new Date(Date.UTC(2026, 10, 25, 20, 0));
    const zone = { timeZone: "Asia/Ho_Chi_Minh", hourCycle: "h23" } as const; // now is 03:00 on the 26th there
    expect(formatMessageTime(new Date(Date.UTC(2026, 10, 25, 18, 5)), "en", zone, now)).toBe("01:05");
    expect(formatMessageTime(instant, "en", zone, now)).toBe("Nov 25, 08:30");
    expect(formatMessageTime(new Date(Date.UTC(2025, 10, 25, 1, 30)), "en", zone, now)).toContain("2025");
    expect(formatListTime(new Date(Date.UTC(2026, 10, 25, 18, 5)), "en", zone, now)).toBe("01:05");
    expect(formatListTime(instant, "en", zone, now)).toBe("11/25");
    expect(formatListTime(instant, "vi", zone, now)).toBe("25/11");
  });

  it("localises weekday names", () => {
    expect(weekdayName(1, "en")).toBe("Monday");
    expect(weekdayName(1, "vi").toLowerCase()).toContain("hai");
  });

  it("knows IANA zones", () => {
    expect(isKnownTimeZone("Asia/Ho_Chi_Minh")).toBe(true);
    expect(isKnownTimeZone("Mars/Olympus")).toBe(false);
  });
});
