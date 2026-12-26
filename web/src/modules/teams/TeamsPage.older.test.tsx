import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import TeamsPage from "./TeamsPage";

// A channel of 120 posts on a server that pages by last activity, newest first, as the API does.
const server = vi.hoisted(() => {
  const at = (minute: number) => new Date(Date.UTC(2026, 11, 1) + minute * 60_000).toISOString();
  const id = (n: number) => `p${String(n).padStart(3, "0")}`;
  const message = (n: number, text: string) => ({ id: `m${n}`, conversationId: id(n), sequence: 1, senderId: "zoe", bodyText: text, bodyHtml: null, sentAt: at(n), editedAt: null, isDeleted: false,
    reactions: [], attachments: [], mentions: [], kind: 0 });
  const posts = new Map<string, { postId: string; subject: string; post: ReturnType<typeof message>; replyCount: number; lastActivityAt: string; replies: never[] }>();
  return {
    layout: 0, asked: 0, fail: false, handlers: new Set<(event: { type: string; payload: unknown }) => void>(), posts, id, at,
    start() { posts.clear(); for (let n = 1; n <= 120; n++) this.write(n, n); this.layout = 0; this.asked = 0; this.fail = false; },
    write(n: number, minute: number) { posts.set(id(n), { postId: id(n), subject: `Post ${n}`, post: message(n, `text ${n}`), replyCount: 0, lastActivityAt: at(minute), replies: [] }); },
    page(before?: { lastActivityAt: string; postId: string }) {
      this.asked++;
      const key = (post: { lastActivityAt: string; postId: string }) => post.lastActivityAt + post.postId;
      return [...posts.values()].sort((a, b) => key(b) < key(a) ? -1 : 1).filter((post) => !before || key(post) < key(before)).slice(0, 50);
    },
  };
});
vi.mock("../../api/client", () => ({
  api: new Proxy({}, { get: (_target, name: string) => (...args: unknown[]) => {
    if (name === "teams") return Promise.resolve([{ id: "t1", name: "Launch", archived: false, myRole: 0, sharedOnly: false, imageKey: null, settings: {},
      channels: [{ id: "c1", name: "General", isGeneral: true, type: 0, hidden: false, pinnedOrder: null, myChannelRole: null, hostTeamId: null, layout: server.layout }] }]);
    if (name === "channelPosts") return server.fail ? Promise.reject(new Error("offline")) : Promise.resolve(server.page(args[2] as never));
    if (name === "channelPost") return Promise.resolve(server.posts.get(args[2] as string));
    return Promise.resolve([]);
  } }),
}));
vi.mock("../../api/activityBadge", () => ({ markChannelActivityRead: () => Promise.resolve() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: (handler: never) => { server.handlers.add(handler); return () => server.handlers.delete(handler); } }));
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ inCall: false, prepare: vi.fn() }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: unknown) => unknown) => pick({ me: { userId: "me", isGuest: false, blockedApps: [] } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
beforeEach(() => server.start());
afterEach(() => { cleanup(); localStorage.clear(); window.history.replaceState(null, "", "/"); });

const shown = () => [...document.querySelectorAll(".bc-post-list article .bc-post-body")].map((body) => Number(/text (\d+)/.exec(body.textContent)?.[1]));
const range = (from: number, to: number) => Array.from({ length: Math.abs(to - from) + 1 }, (_, i) => from + i * Math.sign(to - from));
const open = (query = "") => {
  window.history.replaceState(null, "", `/teams?team=t1&channel=c1${query}`);
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><TeamsPage /></QueryClientProvider>);
};
const older = () => fireEvent.click(screen.getByRole("button", { name: "posts.loadOlder" }));
const activity = (postId: string) => act(async () => { server.handlers.forEach((handler) => handler({ type: "channel.activity", payload: { teamId: "t1", channelId: "c1", postId } })); await Promise.resolve(); });

describe("the older posts of a channel (BUG-334)", () => {
  it.each([[0, "newest first"], [1, "threads, newest last"]])("load page by page to the very first (layout %i: %s)", async (layout) => {
    server.layout = layout;
    open();
    const order = (posts: number[]) => layout === 0 ? posts : [...posts].reverse();
    await waitFor(() => expect(shown()).toEqual(order(range(120, 71))), { timeout: 5000 });
    older();
    await waitFor(() => expect(shown()).toEqual(order(range(120, 21))));
    older();
    await waitFor(() => expect(shown()).toEqual(order(range(120, 1))));
    expect(screen.queryByRole("button", { name: "posts.loadOlder" })).toBeNull();
  }, 20_000);

  it("skip and double nothing while people post and answer", async () => {
    open();
    await waitFor(() => expect(shown()).toHaveLength(50), { timeout: 5000 });
    // An answer to a post not loaded yet, and one to a loaded post, move both to the top; then a new post comes.
    server.write(60, 500);
    await activity(server.id(60));
    server.write(75, 501);
    await activity(server.id(75));
    server.write(121, 502);
    await activity(server.id(121));
    const top = [121, 75, 60];
    await waitFor(() => expect(shown()).toEqual([...top, ...range(120, 71).filter((n) => n !== 75)]));
    older();
    await waitFor(() => expect(shown()).toEqual([...top, ...range(120, 20).filter((n) => !top.includes(n))]));
    older();
    await waitFor(() => expect(shown()).toEqual([...top, ...range(120, 1).filter((n) => !top.includes(n))]));
  }, 20_000);

  it("stay complete when more came than one page holds", async () => {
    open();
    await waitFor(() => expect(shown()).toHaveLength(50), { timeout: 5000 });
    for (let n = 121; n <= 200; n++) server.write(n, n);
    await activity(server.id(200));
    await waitFor(() => expect(shown()).toEqual(range(200, 51)));
  }, 20_000);

  it("follow a change in an older post, without asking for every page again", async () => {
    open();
    await waitFor(() => expect(shown()).toHaveLength(50), { timeout: 5000 });
    older();
    await waitFor(() => expect(shown()).toHaveLength(100));
    const before = server.asked;
    const old = server.posts.get(server.id(30))!;
    server.posts.set(server.id(30), { ...old, post: { ...old.post, bodyText: "text 30 corrected" } });
    await activity(server.id(30));
    expect(await screen.findByText("text 30 corrected")).toBeTruthy();
    expect(server.asked - before).toBe(1);
  }, 20_000);

  it.each([0, 1])("show an old post opened from a link, a pin or a search, and then the ones between (layout %i)", async (layout) => {
    server.layout = layout;
    open(`&post=${server.id(5)}`);
    const order = (posts: number[]) => layout === 0 ? posts : [...posts].reverse();
    await waitFor(() => expect(shown()).toEqual(order([...range(120, 71), 5])), { timeout: 5000 });
    await waitFor(() => expect(document.activeElement?.id).toBe("bc-post-msg-m5"));
    expect(screen.getByText("posts.gap")).toBeTruthy();
    older();
    await waitFor(() => expect(shown()).toEqual(order([...range(120, 21), 5])));
    older();
    await waitFor(() => expect(shown()).toEqual(order(range(120, 1))));
    expect(screen.queryByText("posts.gap")).toBeNull();
  }, 20_000);

  it("say so when they could not be loaded, and load when asked again", async () => {
    open();
    await waitFor(() => expect(shown()).toHaveLength(50), { timeout: 5000 });
    server.fail = true;
    older();
    expect(await screen.findByText("posts.olderFailed")).toBeTruthy();
    server.fail = false;
    older();
    await waitFor(() => expect(shown()).toHaveLength(100));
  }, 20_000);
});
