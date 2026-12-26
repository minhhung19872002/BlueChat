import { afterEach, describe, expect, it, vi } from "vitest";
import { defaultSettings } from "./api/types";
import { dateFormat, formatDateTime, formatListTime, formatMessageTime, fromLocalInput, isKnownTimeZone, localInput, readerTime, readerTimeZone, readerWeekday,
  weekdayName } from "./format";
import { useSession } from "./store/session";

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

describe("the reader's clock (BUG-318)", () => {
  afterEach(() => useSession.getState().clear());
  // 20:30 on Friday 25 December in Honolulu is 06:30 on Saturday in London and 13:30 in Ho Chi Minh City.
  const instant = new Date(Date.UTC(2026, 11, 26, 6, 30));

  it("follows Settings on every screen, and the browser when nothing is chosen", () => {
    useSession.getState().setSettings({ ...defaultSettings, timeZone: "Pacific/Honolulu", hourCycle: "h23" });
    expect(dateFormat("en", { dateStyle: "medium", timeStyle: "short" }).format(instant)).toBe("Dec 25, 2026, 20:30");
    useSession.getState().setSettings({ ...defaultSettings, timeZone: "Asia/Ho_Chi_Minh", hourCycle: "h12" });
    expect(dateFormat("en", { timeStyle: "short" }).format(instant)).toMatch(/^1:30\sPM$/);
    useSession.getState().clear();
    expect(readerTimeZone()).toBe(Intl.DateTimeFormat().resolvedOptions().timeZone);
  });

  it("a typed time means the same clock as the shown one", () => {
    useSession.getState().setSettings({ ...defaultSettings, timeZone: "Pacific/Honolulu" });
    expect(localInput(instant)).toBe("2026-12-25T20:30");
    expect(fromLocalInput("2026-12-25T20:30").toISOString()).toBe(instant.toISOString());
    expect(fromLocalInput("").getTime()).toBeNaN();
    // Tomorrow at nine, and the day of the week, are the reader's too.
    expect(readerTime(instant, 1, 9 * 60).toISOString()).toBe("2026-12-26T19:00:00.000Z");
    expect(readerWeekday(instant)).toBe(5);
  });

  it("no screen formats a time in the browser's zone behind the reader's back", () => {
    const sources = import.meta.glob<string>(["./**/*.tsx", "./**/*.ts", "!./**/*.test.*", "!./format.ts"], { query: "?raw", import: "default", eager: true });
    // Guests have no settings; the meeting window, the files pages and compliance search are not moved over yet.
    const later = /^\.\/(media|modules\/guest|modules\/files)\/|ComplianceAdmin/;
    const bad = Object.entries(sources).filter(([path]) => !later.test(path)).flatMap(([path, text]) =>
      [...text.matchAll(/new Intl\.DateTimeFormat\(([^;]*?)\}\)|toLocale(?:Time|Date)?String\(([^)]*(?:hour|dateStyle|timeStyle)[^)]*)\)/g)]
        .filter((match) => /hour|day|month|dateStyle|timeStyle/.test(match[0]) && !match[0].includes("timeZone")).map((match) => `${path}: ${match[0].slice(0, 80)}`));
    expect(bad).toEqual([]);
  });
});

describe("many dates at once (BUG-357)", () => {
  it("makes one formatter for each language and options, not one for each date", () => {
    const real = Intl.DateTimeFormat;
    const made = vi.spyOn(Intl, "DateTimeFormat").mockImplementation(function (...args: ConstructorParameters<typeof real>) { return new real(...args); } as never);
    const settings = { timeZone: "Asia/Tokyo", hourCycle: "h23" as const };
    const now = new Date("2026-12-26T12:00:00Z");
    const shown = Array.from({ length: 300 }, (_, i) => formatListTime(new Date(now.getTime() - i * 3_600_000), "en-GB", settings, now));
    expect(shown[0]).toBe("21:00");
    expect(shown[30]).toBe("25/12");
    expect(made.mock.calls.length).toBeLessThan(8);
    made.mockRestore();
  });

  it("keeps formats of other zones and clocks apart", () => {
    const at = new Date("2026-12-26T12:00:00Z");
    expect(formatMessageTime(at, "en-GB", { timeZone: "UTC", hourCycle: "h23" }, at)).toBe("12:00");
    expect(formatMessageTime(at, "en-GB", { timeZone: "Asia/Ho_Chi_Minh", hourCycle: "h23" }, at)).toBe("19:00");
  });
});
