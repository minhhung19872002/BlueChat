import { act, cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { clearNotifications } from "../test/clearNotifications";
import "../i18n";

const { activityRead, replyToPost, sendMessage, chatMessageNotice, latestActivity, events } = vi.hoisted(() => ({ activityRead: vi.fn(() => Promise.resolve()), replyToPost: vi.fn(), latestActivity: vi.fn(), sendMessage: vi.fn(), chatMessageNotice: vi.fn(), events: new Set<(event: unknown) => void>() }));
vi.mock("../realtime/gateway", () => ({ onEvent: (next: (event: unknown) => void) => { events.add(next); return () => { events.delete(next); }; } }));
vi.mock("../api/activityBadge", () => ({ latestActivity, chatMessageNotice }));
const playChime = vi.hoisted(() => vi.fn());
vi.mock("./chime", () => ({ playChime }));
vi.mock("../api/client", async (original) => {
  const real = await original<typeof import("../api/client")>();
  return { ...real, api: { ...real.api, sendMessage, replyToPost, activityRead } };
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
afterEach(async () => { cleanup(); await clearNotifications(); vi.clearAllMocks(); delete (window as unknown as { chrome?: unknown }).chrome; });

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

  it("answers a mention in a chat, and a channel's in its post (T-903, T-906)", async () => {
    const mention = { id: "a1", kind: 0, actorId: "ann", actorName: "Ann", place: null, preview: "see this", detail: null, conversationId: "c1", messageId: "m1", teamId: null, postId: null };
    latestActivity.mockResolvedValueOnce(mention).mockResolvedValueOnce({ ...mention, id: "a2", conversationId: "p1", teamId: "t1", channelId: "ch1", postId: "p1" });
    replyToPost.mockResolvedValue({});
    show();
    for (const id of ["a1", "a2"]) {
      await act(async () => { events.forEach((listener) => listener({ type: "activity.new", payload: { id } })); await Promise.resolve(); });
    }
    expect(notified().map(({ path, chat }) => [path, chat])).toEqual([["/chat?c=c1&m=m1", "c1"], ["/teams?team=t1&channel=ch1&post=p1", "p1"]]);
    await say({ type: "reply", chat: "p1", body: "On it" });
    expect(replyToPost).toHaveBeenCalledWith("t1", "ch1", "p1", expect.any(String), "On it");
    expect(sendMessage).not.toHaveBeenCalled();
    replyToPost.mockRejectedValueOnce(new Error("offline"));
    await say({ type: "reply", chat: "p1", body: "Again" });
    expect(notified().at(-1)).toEqual({ type: "notify", title: "Your reply was not sent", body: "Again", path: "/teams?team=t1&channel=ch1&post=p1" });
  });

  it("offers no answer to a reaction, and opens what was reacted to (T-906)", async () => {
    latestActivity.mockResolvedValue({ id: "a3", kind: 6, actorId: "ann", actorName: "Ann", place: "T · C", preview: null, detail: "👍", conversationId: "p1", messageId: "m1",
      teamId: "t1", channelId: "ch1", postId: "p1" });
    show();
    await act(async () => { events.forEach((listener) => listener({ type: "activity.new", payload: { id: "a3" } })); await Promise.resolve(); });
    expect(notified().map(({ path, chat }) => [path, chat])).toEqual([["/teams?team=t1&channel=ch1&post=p1", undefined]]);
    await say({ type: "navigate", path: "/chat?c=other" });
    expect(activityRead).not.toHaveBeenCalled();
    await say({ type: "navigate", path: "/teams?team=t1&channel=ch1&post=p1" });
    expect(activityRead).toHaveBeenCalledWith("a3", true);
  });

  it("makes no sound while Windows is in Do not disturb, and again after (T-909)", async () => {
    latestActivity.mockResolvedValue({ id: "a4", kind: 6, actorId: "ann", actorName: "Ann", place: null, preview: null, detail: "👍", conversationId: "c1" });
    show();
    const hear = () => act(async () => { events.forEach((listener) => listener({ type: "activity.new", payload: { id: "a4" } })); await Promise.resolve(); });
    await say({ type: "windowsQuiet", on: true });
    await hear();
    expect(playChime).not.toHaveBeenCalled();
    await say({ type: "windowsQuiet", on: false });
    await hear();
    expect(playChime).toHaveBeenCalledTimes(1);
  });

  it("gives the words back when they could not be sent", async () => {
    sendMessage.mockRejectedValue(new Error("offline"));
    show();
    await say({ type: "reply", chat: "c1", body: "Yes, at noon" });
    expect(notified()).toEqual([{ type: "notify", title: "Your reply was not sent", body: "Yes, at noon", path: "/chat?c=c1" }]);
    expect(await screen.findByText("Yes, at noon")).toBeTruthy();
  });
});
