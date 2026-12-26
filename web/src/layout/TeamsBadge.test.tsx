import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

let handler: ((event: { type: string; payload: unknown }) => void) | null = null;
vi.mock("../realtime/gateway", () => ({ onEvent: (next: typeof handler) => { handler = next; return () => undefined; } }));
const { teamsBadgeCount } = vi.hoisted(() => ({ teamsBadgeCount: vi.fn() }));
vi.mock("../api/activityBadge", () => ({ teamsBadgeCount, TEAMS_BADGE_REFRESH: "bc:teams-badge" }));
afterEach(() => { cleanup(); vi.useRealTimers(); });
const { TeamsBadge } = await import("./TeamsBadge");

describe("teams badge", () => {
  it("counts channels with unread mentions and looks again on new activity or a channel read", async () => {
    vi.useFakeTimers();
    teamsBadgeCount.mockResolvedValue(3);
    render(<TeamsBadge />);
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(screen.getByLabelText("3 channels with unread mentions").textContent).toBe("3");
    teamsBadgeCount.mockResolvedValue(0);
    act(() => { window.dispatchEvent(new Event("bc:teams-badge")); handler?.({ type: "activity.new", payload: {} }); });
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(teamsBadgeCount).toHaveBeenCalledTimes(2);
    expect(screen.queryByLabelText(/unread mentions/)).toBeNull();
    // A reply in a channel whose new posts are followed counts (T-981); any other channel's activity asks nothing.
    act(() => handler?.({ type: "channel.activity", payload: { postId: "p" } }));
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(teamsBadgeCount).toHaveBeenCalledTimes(2);
    act(() => handler?.({ type: "channel.activity", payload: { postId: "p", followed: true } }));
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(teamsBadgeCount).toHaveBeenCalledTimes(3);
  });
});
