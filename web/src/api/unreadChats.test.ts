import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("../auth/auth", () => ({ sessionHeaders: () => ({}) }));
vi.mock("../config", () => ({ config: () => ({ apiUrl: "" }) }));
afterEach(() => vi.unstubAllGlobals());
const { unreadChatCount } = await import("./activityBadge");

describe("unread chats", () => {
  it("counts unread or marked-unread chats, leaving muted ones out", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue({ ok: true, json: () => Promise.resolve({ data: [
      { unreadCount: 3, markedUnread: false, mutedUntil: null },
      { unreadCount: 0, markedUnread: true, mutedUntil: null },
      { unreadCount: 5, markedUnread: false, mutedUntil: "2999-01-01T00:00:00Z" },
      { unreadCount: 1, markedUnread: false, mutedUntil: "2000-01-01T00:00:00Z" },
      { unreadCount: 0, markedUnread: false, mutedUntil: null },
    ] }) }));
    expect(await unreadChatCount()).toBe(3);
  });
});
