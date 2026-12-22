import { describe, expect, it } from "vitest";
import type { MyPresence } from "../api/presence";
import { doNotDisturb, keepMyPresence } from "./myPresence";

const mine = (over: Partial<MyPresence>, activity: string | null = null) => keepMyPresence({ setStatus: null, setStatusUntil: null, priorityAccess: [],
  presence: { activity } as MyPresence["presence"], ...over } as MyPresence);

describe("Do not disturb (T-891)", () => {
  it("holds everyone but my priority contacts while it lasts", () => {
    expect(doNotDisturb("ann")).toBe(false);
    mine({ setStatus: 2, setStatusUntil: "2026-12-22T10:00:00Z", priorityAccess: ["ann"] });
    const before = Date.parse("2026-12-22T09:00:00Z");
    expect(doNotDisturb("bob", before)).toBe(true);
    expect(doNotDisturb(null, before)).toBe(true);
    expect(doNotDisturb("ann", before)).toBe(false);
    expect(doNotDisturb("bob", Date.parse("2026-12-22T10:01:00Z"))).toBe(false);
  });

  it("holds while I share my screen, unless I chose another status (T-892)", () => {
    mine({}, "Presenting");
    expect(doNotDisturb("bob")).toBe(true);
    mine({ setStatus: 0 }, "Presenting");
    expect(doNotDisturb("bob")).toBe(false);
    mine({}, "InAMeeting");
    expect(doNotDisturb("bob")).toBe(false);
  });
});
