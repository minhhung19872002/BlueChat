import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { notification } from "antd";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../api/meetings";
import "../i18n";

const list = vi.hoisted(() => vi.fn());
vi.mock("../api/meetings", async (original) => ({ ...(await original<typeof import("../api/meetings")>()), meetingsApi: { list: (from: Date, to: Date) => list(from, to) } }));
const session = vi.hoisted(() => ({ settings: { timeZone: "UTC", callSounds: false } as Record<string, unknown> }));
vi.mock("../store/session", () => ({ useSession: (select: (s: unknown) => unknown) => select(session) }));
const { useActiveCall } = await import("../media/activeCall");
const { MeetingReminders, dueReminders } = await import("./MeetingReminders");

const now = new Date("2027-03-01T08:50:00Z").getTime();
const meeting = (change: Partial<Meeting> = {}) => ({ id: "m1", title: "Plan", startAt: "2027-03-01T09:00:00Z", endAt: "2027-03-01T10:00:00Z", cancelled: false,
  myResponse: 1, conversationId: "c1", timeZone: "UTC", ...change }) as Meeting;

beforeEach(() => { localStorage.clear(); vi.useFakeTimers({ toFake: ["Date", "setInterval", "clearInterval"], now }); });
afterEach(() => { cleanup(); notification.destroy(); vi.useRealTimers(); vi.clearAllMocks(); });

describe("reminders before a meeting (T-1005)", () => {
  it("come at my usual time, or the one chosen for the meeting", () => {
    const due = (m: Partial<Meeting>, usual = 15) => dueReminders([meeting(m)], now, usual, new Set()).length === 1;
    expect(due({})).toBe(true);
    expect(due({ startAt: "2027-03-01T09:06:00Z" })).toBe(false);
    expect(due({ startAt: "2027-03-01T09:06:00Z", myReminder: 30 })).toBe(true);
    expect(due({ myReminder: -1 })).toBe(false);
    expect(due({}, -1)).toBe(false);
    expect(due({ myReminder: 10 }, -1)).toBe(true);
    expect(due({ cancelled: true })).toBe(false);
    expect(due({ myResponse: 3 })).toBe(false);
    expect(due({ startAt: "2027-03-01T08:49:00Z" })).toBe(false);
    // Whole days begin at midnight: only when asked for.
    expect(due({ allDay: true })).toBe(false);
    expect(due({ allDay: true, myReminder: 60 })).toBe(true);
    expect(dueReminders([meeting()], now, 15, new Set(["m1:2027-03-01T09:00:00Z"]))).toEqual([]);
  });

  it("are shown once on this device and open the calendar", async () => {
    list.mockResolvedValue([meeting()]);
    const app = <MemoryRouter><Routes><Route path="/calendar" element={<p>calendar page</p>} /><Route path="*" element={<MeetingReminders />} /></Routes></MemoryRouter>;
    render(app);
    expect(await screen.findByText("Plan")).toBeTruthy();
    expect(screen.getByText(/^Starts .*09:00/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Open calendar" }));
    expect(await screen.findByText("calendar page")).toBeTruthy();
    // Opened again on this device: nothing more is due.
    cleanup();
    list.mockClear();
    render(app);
    await act(async () => { await vi.advanceTimersByTimeAsync(61_000); });
    expect(list).toHaveBeenCalledTimes(1);
  });

  it("go once I am in that meeting, not when I am in another (BUG-364)", async () => {
    const open = vi.spyOn(notification, "open").mockImplementation(() => undefined);
    const destroy = vi.spyOn(notification, "destroy").mockImplementation(() => undefined);
    list.mockResolvedValue([meeting()]);
    render(<MemoryRouter><MeetingReminders /></MemoryRouter>);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(open).toHaveBeenCalled();
    act(() => useActiveCall.getState().set("c2"));
    expect(destroy).not.toHaveBeenCalled();
    act(() => useActiveCall.getState().set("c1"));
    expect(destroy).toHaveBeenCalledWith("reminder:m1:2027-03-01T09:00:00Z");
    act(() => useActiveCall.getState().set(null));
    open.mockRestore(); destroy.mockRestore();
  });

  it("say nothing for a meeting moved since the calendar was read", async () => {
    list.mockResolvedValueOnce([meeting({ title: "Moved", startAt: "2027-03-01T09:06:00Z" })]).mockResolvedValue([meeting({ title: "Moved", startAt: "2027-03-01T15:00:00Z" })]);
    render(<MemoryRouter><MeetingReminders /></MemoryRouter>);
    await act(async () => { await vi.advanceTimersByTimeAsync(121_000); });
    expect(list).toHaveBeenCalledTimes(2);
    expect(screen.queryByText("Moved")).toBeNull();
  });
});
