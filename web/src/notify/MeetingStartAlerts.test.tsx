import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../api/meetings";

import "../i18n";
const list = vi.fn();
vi.mock("../api/meetings", async (original) => ({ ...(await original<typeof import("../api/meetings")>()), meetingsApi: { list: (...a: unknown[]) => list(...a) } }));
vi.mock("./chime", () => ({ playChime: vi.fn() }));
afterEach(() => { cleanup(); vi.clearAllMocks(); sessionStorage.clear(); document.body.innerHTML = ""; });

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
});
