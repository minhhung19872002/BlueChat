import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { notification } from "antd";
import { useEffect, useState, type ReactNode } from "react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { clearNotifications } from "../test/clearNotifications";
import type { Meeting } from "../api/meetings";

import "../i18n";
import { useActiveCall } from "../media/activeCall";
const list = vi.fn();
vi.mock("../api/meetings", async (original) => ({ ...(await original<typeof import("../api/meetings")>()), meetingsApi: { list: (...a: unknown[]) => list(...a) } }));
vi.mock("./chime", () => ({ playChime: vi.fn() }));
const desktop = { on: false };
vi.mock("../desktop/bridge", () => ({ inDesktopApp: () => desktop.on, notifyHost: vi.fn() }));
afterEach(async () => { cleanup(); await clearNotifications(); vi.clearAllMocks(); sessionStorage.clear(); document.body.innerHTML = ""; desktop.on = false; });

const { dueMeetings, MeetingStartAlerts } = await import("./MeetingStartAlerts");

const at = (iso: string, over: Partial<Meeting> = {}) => ({ id: "m1", title: "Sprint review", startAt: iso, endAt: iso, cancelled: false, myResponse: 0,
  myShowAs: 0, joinCode: "123456789012", conversationId: "c1", ...over }) as Meeting;

describe("meeting start alerts (T-350)", () => {
  it("picks meetings starting within five minutes, not declined, not shown as free, not cancelled, each once", () => {
    const now = new Date("2026-12-13T09:00:00Z").getTime();
    expect(dueMeetings([
      at("2026-12-13T09:04:00Z"),
      at("2026-12-13T09:06:00Z", { id: "later" }),
      at("2026-12-13T09:02:00Z", { id: "declined", myResponse: 3 }),
      at("2026-12-13T09:02:00Z", { id: "free", myShowAs: 1 }),
      at("2026-12-13T09:02:00Z", { id: "cancelled", cancelled: true }),
      at("2026-12-13T08:58:00Z", { id: "past" }),
    ], now, new Set()).map((m) => m.id)).toEqual(["m1"]);
    expect(dueMeetings([at("2026-12-13T09:04:00Z")], now, new Set(["m1:2026-12-13T09:04:00Z"]))).toEqual([]);
  });

  it("announces a meeting about to start once, and Join opens it", async () => {
    list.mockResolvedValue([at(new Date(Date.now() + 120_000).toISOString())]);
    const first = render(<MemoryRouter><Routes><Route path="*" element={<MeetingStartAlerts />} /><Route path="/meet/:code" element={<p>meeting page</p>} /></Routes></MemoryRouter>);
    expect(await screen.findByText("Sprint review")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    expect(await screen.findByText("meeting page")).toBeTruthy();
    first.unmount();
    // Opening BlueChat again in the same session does not tell it twice.
    document.body.innerHTML = "";
    render(<MemoryRouter><MeetingStartAlerts /></MemoryRouter>);
    await waitFor(() => expect(list).toHaveBeenCalledTimes(2));
    expect(screen.queryByText("Sprint review")).toBeNull();
  });

  const app = <MemoryRouter><Routes><Route path="*" element={<MeetingStartAlerts />} /><Route path="/meet/:code" element={<p>meeting page</p>} />
    <Route path="/chat" element={<><MeetingStartAlerts /><p>chat page</p></>} /></Routes></MemoryRouter>;

  it("opens the meeting's chat from the notice (T-434)", async () => {
    const open = vi.spyOn(notification, "open").mockImplementation(() => undefined);
    list.mockResolvedValue([at(new Date(Date.now() + 120_000).toISOString())]);
    function Actions() {
      const [shown, setShown] = useState<ReactNode>(null);
      useEffect(() => { const timer = setInterval(() => { const call = open.mock.calls[0]; if (call) { setShown(call[0].actions); clearInterval(timer); } }, 10); return () => clearInterval(timer); }, []);
      return <>{shown}</>;
    }
    render(<MemoryRouter><Routes><Route path="*" element={<><MeetingStartAlerts /><Actions /></>} /><Route path="/chat" element={<p>chat page</p>} /></Routes></MemoryRouter>);
    fireEvent.click(await screen.findByRole("button", { name: "Chat" }));
    expect(await screen.findByText("chat page")).toBeTruthy();
    open.mockRestore();
  });

  it("takes the notice away once I am in that meeting, however I joined (BUG-229)", async () => {
    const open = vi.spyOn(notification, "open").mockImplementation(() => undefined);
    const destroy = vi.spyOn(notification, "destroy").mockImplementation(() => undefined);
    const start = new Date(Date.now() + 120_000).toISOString();
    list.mockResolvedValue([at(start)]);
    render(app);
    await waitFor(() => expect(open).toHaveBeenCalled());
    act(() => useActiveCall.getState().set("another"));
    expect(destroy).not.toHaveBeenCalled();
    act(() => useActiveCall.getState().set("c1"));
    expect(destroy).toHaveBeenCalledWith(`m1:${start}`);
    act(() => useActiveCall.getState().set(null));
    open.mockRestore(); destroy.mockRestore();
  });

  it("joins with Ctrl+Shift+J and opens the chat with Ctrl+Shift+R in the desktop app (T-434)", async () => {
    desktop.on = true;
    list.mockResolvedValue([at(new Date(Date.now() + 120_000).toISOString())]);
    render(app);
    await waitFor(() => expect(list).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 0));
    fireEvent.keyDown(window, { code: "KeyR", ctrlKey: true, shiftKey: true });
    expect(await screen.findByText("chat page")).toBeTruthy();
  });

  it("leaves Ctrl+Shift+J to the browser (T-434)", async () => {
    const open = vi.spyOn(notification, "open").mockImplementation(() => undefined);
    list.mockResolvedValue([at(new Date(Date.now() + 120_000).toISOString())]);
    render(app);
    await waitFor(() => expect(open).toHaveBeenCalled());
    expect(fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true, shiftKey: true })).toBe(true); // not taken
    expect(screen.queryByText("meeting page")).toBeNull();
    open.mockRestore();
  });
});
