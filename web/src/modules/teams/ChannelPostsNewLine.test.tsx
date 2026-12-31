import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { count?: number }) => values?.count !== undefined ? `${key}:${values.count}` : key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
afterEach(cleanup);

const message = (id: string, senderId: string, sentAt: string): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId, clientMessageId: id, kind: 0, bodyHtml: "", bodyText: id, importance: 0, event: null,
  reactions: [], sentAt, editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
// Newest first, as the API lists them.
const posts: ChannelPostView[] = [
  { postId: "p4", subject: "Fourth", post: message("m4", "ben", "2026-12-14T09:00:00Z"), replyCount: 0, replies: [] },
  { postId: "p3", subject: "Third", post: message("m3", "ben", "2026-12-14T08:00:00Z"), replyCount: 0, replies: [] },
  { postId: "p2", subject: "Mine", post: message("m2", "me", "2026-12-14T07:30:00Z"), replyCount: 0, replies: [] },
  { postId: "p1", subject: "First", post: message("m1", "ann", "2026-12-13T08:00:00Z"), replyCount: 0, replies: [] },
];
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: false, onShowAllReplies: vi.fn(), onOrderChange: vi.fn(),
  onPost: vi.fn(), onReply: vi.fn(), currentUserId: "me", posts };
const items = () => [...document.querySelectorAll(".bc-post-list > li")].map((li) => li.querySelector(".bc-chat-new-line") ? `--${li.querySelector("article")?.getAttribute("aria-label")}` : li.querySelector("article")?.getAttribute("aria-label"));

describe("the \"New messages\" line in a channel (T-471)", () => {
  it("goes above the first post by someone else since the last visit, oldest first", () => {
    render(<ChannelPosts {...base} newestFirst={false} newSince="2026-12-14T07:00:00.000+00:00" />);
    // My own post after the visit is not new to me.
    expect(items()).toEqual(["First", "Mine", "--Third", "Fourth"]);
    expect(screen.getByRole("separator", { name: "chat.newMessages" })).toBeTruthy();
  });

  it("goes below the oldest new post when the newest are on top", () => {
    render(<ChannelPosts {...base} newestFirst newSince="2026-12-14T07:00:00Z" />);
    expect(items()).toEqual(["Fourth", "Third", "--Mine", "First"]);
  });

  it("is not shown for a first visit, nor when everything is new", () => {
    render(<ChannelPosts {...base} newestFirst={false} newSince={null} />);
    expect(screen.queryByRole("separator")).toBeNull();
    cleanup();
    render(<ChannelPosts {...base} newestFirst={false} newSince="2026-12-01T00:00:00Z" />);
    expect(screen.queryByRole("separator")).toBeNull();
  });

  it("works in the threads layout too", () => {
    render(<ChannelPosts {...base} layout="threads" newestFirst={false} newSince="2026-12-14T08:30:00Z" />);
    expect(items()).toEqual(["First", "Mine", "Third", "--Fourth"].map((s) => s.startsWith("--") ? "--posts.untitled" : "posts.untitled"));
  });

  it("says how many replies by others came since, in an older post (T-473)", () => {
    const withReplies = posts.map((item) => item.postId !== "p1" ? item : { ...item, replyCount: 4, replies: [
      message("r1", "ben", "2026-12-13T09:00:00Z"), message("r2", "ben", "2026-12-14T08:10:00Z"),
      message("r3", "me", "2026-12-14T08:20:00Z"), message("r4", "cat", "2026-12-14T08:30:00Z")] });
    render(<ChannelPosts {...base} posts={withReplies} newestFirst={false} newSince="2026-12-14T08:00:00Z" />);
    const first = screen.getByRole("article", { name: "First" });
    expect(first.querySelector(".bc-post-new-replies")?.textContent).toBe("posts.newReplies:2");
    expect(screen.getByRole("article", { name: "Fourth" }).querySelector(".bc-post-new-replies")).toBeNull(); // new itself
  });
});

describe("where a channel opens (T-1046)", () => {
  const into = vi.fn();
  const placed = (chosen: string | null, newestFirst: boolean, late = false) => {
    into.mockClear();
    localStorage.clear();
    if (chosen) localStorage.setItem("bc.channelOpening", chosen);
    Element.prototype.scrollIntoView = into;
    const view = render(<ChannelPosts {...base} newestFirst={newestFirst} newSince={late ? null : "2026-12-14T07:00:00Z"} />);
    if (late) view.rerender(<ChannelPosts {...base} newestFirst={newestFirst} newSince="2026-12-14T07:00:00Z" />);
    const calls = into.mock.calls.map((call) => call[0].block);
    cleanup();
    return calls;
  };
  afterEach(() => { localStorage.clear(); Reflect.deleteProperty(Element.prototype, "scrollIntoView"); });

  it("goes to the last read post when chosen, whichever way the posts run", () => {
    expect(placed("lastRead", true)).toEqual(["center"]);
    expect(placed("lastRead", false)).toEqual(["start"]);
    // The visit before this one may be known only once the posts are shown.
    expect(placed("lastRead", true, true)).toEqual(["center"]);
  });

  it("goes to the newest post when chosen, and by itself only with the newest on top", () => {
    expect(placed("newest", true)).toEqual([]);
    expect(placed("newest", false)).toEqual([]);
    expect(placed(null, true)).toEqual([]);
    expect(placed(null, false)).toEqual(["start"]);
  });
});
