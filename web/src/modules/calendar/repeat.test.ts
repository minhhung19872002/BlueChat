import { describe, expect, it } from "vitest";
import i18n from "../../i18n";
import { cadenceRule, customFrom, describeRepeat, firstDayOf, monthDaysOf } from "./repeat";

const day = (text: string) => new Date(`${text}T00:00:00Z`);

describe("a series' rule in words (T-979)", () => {
  it.each([
    ["FREQ=DAILY", "Every day", "Mỗi ngày"],
    ["FREQ=DAILY;INTERVAL=3;COUNT=1", "Every 3 days, 1 time", "Mỗi 3 ngày, 1 lần"],
    ["FREQ=DAILY;INTERVAL=2;BYDAY=MO", "Every 2 days, only on Monday", "Mỗi 2 ngày, chỉ vào Thứ Hai"],
    ["FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", "Every weekday", "Mỗi ngày làm việc"],
    ["FREQ=WEEKLY", "Every week on Tuesday", "Mỗi tuần vào Thứ Ba"],
    ["FREQ=WEEKLY;INTERVAL=2;BYDAY=FR,MO,WE;COUNT=6", "Every 2 weeks on Monday, Wednesday, and Friday, 6 times", "Mỗi 2 tuần vào Thứ Hai, Thứ Tư và Thứ Sáu, 6 lần"],
    ["FREQ=MONTHLY", "Every month on day 12", "Mỗi tháng vào ngày 12"],
    ["FREQ=MONTHLY;BYMONTHDAY=-1", "Every month on the last day", "Mỗi tháng vào ngày cuối cùng"],
    ["FREQ=MONTHLY;BYDAY=2TU,-1FR", "Every month on the second Tuesday and the last Friday", "Mỗi tháng vào Thứ Ba lần thứ 2 và Thứ Sáu cuối cùng"],
    ["FREQ=MONTHLY;BYDAY=SU", "Every month on every Sunday", "Mỗi tháng vào mọi Chủ Nhật"],
    ["FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", "Every month on the last weekday", "Mỗi tháng vào ngày làm việc cuối cùng"],
    ["FREQ=YEARLY", "Every year on January 12", "Mỗi năm vào 12 tháng 1"],
    ["FREQ=YEARLY;INTERVAL=2;BYDAY=2TU;BYMONTH=3", "Every 2 years on the second Tuesday of March", "Mỗi 2 năm vào Thứ Ba lần thứ 2 của tháng 3"],
    // Until the end of 30 June in New York, which is 1 July in UTC.
    ["FREQ=DAILY;UNTIL=20270701T035900Z", "Every day, until Jun 30, 2027", "Mỗi ngày, đến 30 thg 6, 2027"],
    ["FREQ=DAILY;UNTIL=20270630", "Every day, until Jun 30, 2027", "Mỗi ngày, đến 30 thg 6, 2027"],
  ])("%s", (rule, en, vi) => {
    const say = (language: string) => describeRepeat(rule, day("2027-01-12"), "America/New_York", i18n.getFixedT(language), language);
    expect(say("en")).toBe(en);
    expect(say("vi").toLocaleLowerCase("vi")).toBe(vi.toLocaleLowerCase("vi"));
  });
});

describe("the first day of a series", () => {
  it("is the next of its weekdays, in the weeks the interval counts from the chosen day", () => {
    const first = (rule: string | null, start: string) => firstDayOf(rule, day(start)).toISOString().slice(0, 10);
    expect(first(null, "2027-01-02")).toBe("2027-01-02");
    expect(first("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", "2027-01-02")).toBe("2027-01-04"); // a Saturday
    expect(first("FREQ=WEEKLY;BYDAY=TU,TH", "2027-01-02")).toBe("2027-01-05");
    expect(first("FREQ=WEEKLY;INTERVAL=2;BYDAY=TU", "2027-01-02")).toBe("2027-01-12"); // as the server's RecurrenceTests
    expect(first("FREQ=WEEKLY;INTERVAL=2;BYDAY=SU", "2027-01-02")).toBe("2027-01-03");
    expect(first("FREQ=MONTHLY", "2027-01-31")).toBe("2027-01-31");
  });
});

it("a monthly or yearly repeat keeps the date or the weekday, a fifth one only as the last", () => {
  const rule = (on: "nth" | "last" | "date", iso: string, unit: "MONTHLY" | "YEARLY" = "MONTHLY") => cadenceRule({ unit, every: 1, days: null, on }, day(iso));
  expect(monthDaysOf(day("2027-03-09"))).toEqual(["date", "nth"]);
  expect(monthDaysOf(day("2027-03-26"))).toEqual(["date", "nth", "last"]);
  expect(monthDaysOf(day("2027-03-31"))).toEqual(["date", "last"]);
  expect(monthDaysOf(day("2027-02-22"))).toEqual(["date", "nth", "last"]);
  expect(rule("date", "2027-03-09")).toBe("FREQ=MONTHLY");
  expect(rule("nth", "2027-03-09")).toBe("FREQ=MONTHLY;BYDAY=2TU");
  expect(rule("last", "2027-03-26")).toBe("FREQ=MONTHLY;BYDAY=-1FR");
  expect(rule("nth", "2027-03-31")).toBe("FREQ=MONTHLY;BYDAY=-1WE"); // another day chosen: the choice follows it
  expect(rule("last", "2027-03-09")).toBe("FREQ=MONTHLY;BYDAY=2TU");
  expect(rule("nth", "2027-03-09", "YEARLY")).toBe("FREQ=YEARLY;BYDAY=2TU;BYMONTH=3");
  expect(customFrom("FREQ=MONTHLY;BYDAY=-1FR", "UTC").cadence).toEqual({ unit: "MONTHLY", every: 1, days: null, on: "last" });
  expect(customFrom("FREQ=MONTHLY;BYDAY=3FR", "UTC").cadence.on).toBe("nth");
});

it("a custom repeat takes over the interval, days and end a series has", () => {
  expect(customFrom("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=7", "UTC")).toEqual({ cadence: { unit: "WEEKLY", every: 1, days: ["MO", "TU", "WE", "TH", "FR"] }, end: { kind: "count", count: 7 } });
  expect(customFrom("FREQ=YEARLY;INTERVAL=2;UNTIL=20270701T035900Z", "America/New_York")).toEqual({ cadence: { unit: "YEARLY", every: 2, days: null }, end: { kind: "until", day: "2027-06-30" } });
  expect(customFrom("FREQ=DAILY", "UTC").end).toEqual({ kind: "never" });
});
