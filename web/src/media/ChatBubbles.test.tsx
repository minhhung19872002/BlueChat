import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { UserEvent } from "../api/types";

let handler: ((event: UserEvent) => void) | null = null;
vi.mock("../realtime/gateway", () => ({ onEvent: (next: typeof handler) => { handler = next; return () => { handler = null; }; } }));
const { ChatBubbles, BUBBLE_MS } = await import("./ChatBubbles");
afterEach(() => { cleanup(); vi.useRealTimers(); });

const message = (id: string, conversationId: string, senderId: string, senderName: string, preview: string | null): UserEvent => ({
  id: `e-${id}`, tenantId: "t", userId: "me", type: "chat.message.created", occurredAt: "2026-12-14T00:00:00Z",
  payload: { conversationId, message: { id, senderId, senderName, preview } },
});

describe("chat bubbles in a call (T-367)", () => {
  it("floats others' new messages of the meeting chat for a while, the newest three, and opens the chat", () => {
    vi.useFakeTimers();
    const open = vi.fn();
    render(<ChatBubbles conversationId="c1" me="me" onOpen={open} />);
    act(() => {
      handler!(message("m1", "c1", "lan", "Lan", "Chào cả nhà"));
      handler!(message("m2", "other", "lan", "Lan", "Another chat")); // not this meeting
      handler!(message("m3", "c1", "me", "Me", "Mine")); // my own
      handler!(message("m4", "c1", "ann", "Ann", null)); // no text (a file, a card)
    });
    expect(screen.getByText("Chào cả nhà")).toBeTruthy();
    expect(screen.queryByText("Another chat")).toBeNull();
    expect(screen.queryByText("Mine")).toBeNull();
    expect(screen.getAllByRole("listitem")).toHaveLength(1);

    // Only files: their names (BUG-164).
    act(() => handler!({ ...message("m9", "c1", "ann", "Ann", ""), payload: { conversationId: "c1", message: { id: "m9", senderId: "ann", senderName: "Ann", preview: "", files: "plan.docx +1" } } }));
    expect(screen.getByText("plan.docx +1")).toBeTruthy();

    act(() => { for (const n of [5, 6, 7]) handler!(message(`m${n}`, "c1", "ann", "Ann", `Tin ${n}`)); });
    expect(screen.getAllByRole("listitem").map((item) => item.textContent)).toEqual(["AnnTin 5", "AnnTin 6", "AnnTin 7"]);
    fireEvent.click(screen.getByRole("button", { name: "Open the chat. Ann: Tin 6" }));
    expect(open).toHaveBeenCalled();

    act(() => { vi.advanceTimersByTime(BUBBLE_MS + 1); });
    expect(screen.queryByRole("listitem")).toBeNull();
  });

  it("mutes from a bubble until it is shown again", () => {
    render(<ChatBubbles conversationId="c1" onOpen={() => undefined} />);
    act(() => { handler!(message("m1", "c1", "lan", "Lan", "Hello")); });
    fireEvent.click(screen.getByRole("button", { name: "Mute chat bubbles" }));
    expect(screen.queryByText("Hello")).toBeNull();
    act(() => { handler!(message("m2", "c1", "lan", "Lan", "Again")); });
    expect(screen.queryByText("Again")).toBeNull();
  });
});
