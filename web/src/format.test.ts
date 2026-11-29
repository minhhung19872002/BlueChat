import { describe, expect, it } from "vitest";
import { formatDateTime, isKnownTimeZone, weekdayName } from "./format";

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

  it("localises weekday names", () => {
    expect(weekdayName(1, "en")).toBe("Monday");
    expect(weekdayName(1, "vi").toLowerCase()).toContain("hai");
  });

  it("knows IANA zones", () => {
    expect(isKnownTimeZone("Asia/Ho_Chi_Minh")).toBe(true);
    expect(isKnownTimeZone("Mars/Olympus")).toBe(false);
  });
});
