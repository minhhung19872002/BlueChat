import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../api/meetings";

import "../i18n";
const list = vi.fn();
vi.mock("../api/meetings", async (original) => ({ ...(await original<typeof import("../api/meetings")>()), meetingsApi: { list: (...a: unknown[]) => list(...a) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); sessionStorage.clear(); });

const listeners = new Set<(event: { type: string }) => void>();
vi.mock("../realtime/gateway", () => ({ onEvent: (listener: (event: { type: string }) => void) => { listeners.add(listener); return () => { listeners.delete(listener); }; } }));

const { meetingsInProgress, MeetingJoinBar } = await import("./MeetingJoinBar");
const { useActiveCall } = await import("../media/activeCall");
function Where() { const location = useLocation(); return <p>at {location.pathname}</p>; }

const meeting = (over: Partial<Meeting> = {}) => ({ id: "m1", title: "Sprint review", startAt: new Date(Date.now() - 600_000).toISOString(),
  endAt: new Date(Date.now() + 1_800_000).toISOString(), cancelled: false, myResponse: 0, myShowAs: 0, joinCode: "123456789012",
  conversationId: "c1", ...over }) as Meeting;

describe("the meeting join bar (T-687)", () => {
  it("picks meetings going on now, not declined, not shown as free, not cancelled", () => {
    const now = new Date("2026-12-15T09:00:00Z").getTime();
    const span = (start: string, end: string, over: Partial<Meeting> = {}) => meeting({ startAt: start, endAt: end, ...over });
    expect(meetingsInProgress([
      span("2026-12-15T08:30:00Z", "2026-12-15T09:30:00Z", { id: "now" }),
      span("2026-12-15T09:05:00Z", "2026-12-15T10:00:00Z", { id: "later" }),
      span("2026-12-15T08:00:00Z", "2026-12-15T09:00:00Z", { id: "ended" }),
      span("2026-12-15T08:30:00Z", "2026-12-15T09:30:00Z", { id: "declined", myResponse: 3 }),
      span("2026-12-15T08:30:00Z", "2026-12-15T09:30:00Z", { id: "free", myShowAs: 1 }),
      span("2026-12-15T08:30:00Z", "2026-12-15T09:30:00Z", { id: "cancelled", cancelled: true }),
    ], now).map((m) => m.id)).toEqual(["now"]);
  });

  it("offers to join a meeting going on, not the one I am in, and closes for the session", async () => {
    list.mockResolvedValue([meeting()]);
    const { unmount } = render(<MemoryRouter initialEntries={["/chat"]}><Routes><Route path="*" element={<><MeetingJoinBar /><Where /></>} /></Routes></MemoryRouter>);
    expect(await screen.findByText("Sprint review is going on")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    expect(screen.getByText("at /meet/123456789012")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Close the bar for Sprint review" }));
    expect(screen.queryByText("Sprint review is going on")).toBeNull();
    unmount();
    list.mockClear();
    render(<MemoryRouter><MeetingJoinBar /></MemoryRouter>);
    await waitFor(() => expect(list).toHaveBeenCalled());
    await new Promise((done) => setTimeout(done, 0));
    expect(screen.queryByText("Sprint review is going on")).toBeNull();
    cleanup();
    sessionStorage.clear();
    list.mockClear();
    useActiveCall.setState({ conversationId: "c1" });
    render(<MemoryRouter><MeetingJoinBar /></MemoryRouter>);
    await waitFor(() => expect(list).toHaveBeenCalled());
    await new Promise((done) => setTimeout(done, 0));
    expect(screen.queryByText("Sprint review is going on")).toBeNull();
    useActiveCall.setState({ conversationId: null });
  });

  it("goes at once when the meeting's call ends (BUG-212)", async () => {
    list.mockResolvedValue([meeting()]);
    render(<MemoryRouter><MeetingJoinBar /></MemoryRouter>);
    expect(await screen.findByText("Sprint review is going on")).toBeTruthy();
    list.mockResolvedValue([meeting({ endAt: new Date(Date.now() - 1000).toISOString() })]);
    act(() => { for (const listener of listeners) listener({ type: "call.ended" }); });
    await waitFor(() => expect(screen.queryByText("Sprint review is going on")).toBeNull());
  });
});
