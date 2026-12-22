import { act, cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const { sendMessage, chatMessageNotice, latestActivity, events } = vi.hoisted(() => ({ latestActivity: vi.fn(), sendMessage: vi.fn(), chatMessageNotice: vi.fn(), events: new Set<(event: unknown) => void>() }));
vi.mock("../realtime/gateway", () => ({ onEvent: (next: (event: unknown) => void) => { events.add(next); return () => { events.delete(next); }; } }));
vi.mock("../api/activityBadge", () => ({ latestActivity, chatMessageNotice }));
vi.mock("./chime", () => ({ playChime: vi.fn() }));
vi.mock("../api/client", async (original) => {
  const real = await original<typeof import("../api/client")>();
  return { ...real, api: { ...real.api, sendMessage } };
});
const { useSession } = await import("../store/session");
const { InAppNotifications } = await import("./InAppNotifications");

const post = vi.fn();
const host = new Set<(event: { data: unknown }) => void>();
beforeEach(() => {
  (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: post, addEventListener: (_: string, l: (event: { data: unknown }) => void) => host.add(l),
    removeEventListener: (_: string, l: (event: { data: unknown }) => void) => host.delete(l) } };
  useSession.setState({ me: { userId: "me" } as never });
});
afterEach(() => { cleanup(); vi.clearAllMocks(); delete (window as unknown as { chrome?: unknown }).chrome; });

const show = () => render(<MemoryRouter initialEntries={["/chat"]}><InAppNotifications /></MemoryRouter>);
const say = (data: unknown) => act(async () => { host.forEach((listener) => listener({ data })); await Promise.resolve(); });
const notified = () => post.mock.calls.map(([json]) => JSON.parse(json as string) as Record<string, string>).filter((m) => m.type === "notify");

describe("answering a chat message in the desktop app's notification (T-902)", () => {
  it("names the chat to the app and sends what the person wrote there", async () => {
    chatMessageNotice.mockResolvedValue({ sender: "Ann", text: "Lunch?", mentionsMe: false });
    sendMessage.mockResolvedValue({});
    show();
    await act(async () => {
      events.forEach((listener) => listener({ type: "chat.message.created", payload: { conversationId: "c1", message: { sequence: 4, senderId: "ann", kind: 0, isDeleted: false } } }));
      await Promise.resolve();
    });
    expect(notified()).toEqual([{ type: "notify", title: "Ann", body: "Lunch?", path: "/chat?c=c1&s=4", chat: "c1" }]);
    await say({ type: "reply", chat: "c1", body: "Yes" });
    expect(sendMessage).toHaveBeenCalledWith("c1", expect.any(String), "Yes");
    await say({ type: "reply", chat: "c1", body: "  " });
    expect(sendMessage).toHaveBeenCalledTimes(1);
  });

  it("answers a mention in a chat too, not one in a channel (T-903)", async () => {
    const mention = { id: "a1", kind: 0, actorId: "ann", actorName: "Ann", place: null, preview: "see this", detail: null, conversationId: "c1", messageId: "m1", teamId: null, postId: null };
    latestActivity.mockResolvedValueOnce(mention).mockResolvedValueOnce({ ...mention, id: "a2", teamId: "t1", postId: "p1" });
    show();
    for (const id of ["a1", "a2"]) {
      await act(async () => { events.forEach((listener) => listener({ type: "activity.new", payload: { id } })); await Promise.resolve(); });
    }
    expect(notified().map(({ path, chat }) => [path, chat])).toEqual([["/chat?c=c1&m=m1", "c1"], ["/activity", undefined]]);
  });

  it("gives the words back when they could not be sent", async () => {
    sendMessage.mockRejectedValue(new Error("offline"));
    show();
    await say({ type: "reply", chat: "c1", body: "Yes, at noon" });
    expect(notified()).toEqual([{ type: "notify", title: "Your reply was not sent", body: "Yes, at noon", path: "/chat?c=c1" }]);
    expect(await screen.findByText("Yes, at noon")).toBeTruthy();
  });
});
