import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

let handler: ((event: { type: string; payload: unknown }) => void) | null = null;
vi.mock("../realtime/gateway", () => ({ onEvent: (next: typeof handler) => { handler = next; return () => undefined; } }));
const { unreadChatCount } = vi.hoisted(() => ({ unreadChatCount: vi.fn() }));
vi.mock("../api/activityBadge", () => ({ unreadChatCount }));
afterEach(() => { cleanup(); vi.useRealTimers(); });
const { ChatBadge } = await import("./ChatBadge");

describe("chat badge", () => {
  it("counts chats with unread messages and looks again once after a burst of events", async () => {
    vi.useFakeTimers();
    unreadChatCount.mockResolvedValue(2);
    render(<ChatBadge />);
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(screen.getByLabelText("2 chats with unread messages").textContent).toBe("2");
    unreadChatCount.mockResolvedValue(0);
    act(() => { handler?.({ type: "chat.list.changed", payload: {} }); handler?.({ type: "chat.message.created", payload: {} }); });
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(unreadChatCount).toHaveBeenCalledTimes(2);
    expect(screen.queryByLabelText(/chats with unread/)).toBeNull();
    // Messages that came while not connected are told by no event (BUG-180).
    unreadChatCount.mockResolvedValue(3);
    act(() => { window.dispatchEvent(new Event("bc:connected")); });
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(screen.getByLabelText("3 chats with unread messages").textContent).toBe("3");
  });
});
