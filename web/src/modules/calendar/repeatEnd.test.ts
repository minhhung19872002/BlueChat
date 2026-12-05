import { describe, expect, it } from "vitest";
import { REPEATS, withEnd } from "./NewMeetingDialog";

describe("how a series ends (T-141)", () => {
  it("ends after a number of meetings, kept within what the server takes", () => {
    expect(withEnd(REPEATS.weekly!(new Date("2026-12-10T00:00:00Z")), { kind: "count", count: 6 }, "Asia/Ho_Chi_Minh")).toBe("FREQ=WEEKLY;BYDAY=TH;COUNT=6");
    expect(withEnd("FREQ=DAILY", { kind: "count", count: 5000 }, "UTC")).toBe("FREQ=DAILY;COUNT=999");
    expect(withEnd(null, { kind: "count", count: 3 }, "UTC")).toBeNull();
  });

  it("ends on a day: the end of that day in the meeting's zone, written in UTC", () => {
    expect(withEnd("FREQ=MONTHLY", { kind: "until", day: "2027-06-30" }, "Asia/Ho_Chi_Minh")).toBe("FREQ=MONTHLY;UNTIL=20270630T165900Z");
    expect(withEnd("FREQ=MONTHLY", { kind: "until", day: "2027-06-30" }, "America/New_York")).toBe("FREQ=MONTHLY;UNTIL=20270701T035900Z");
  });
});
