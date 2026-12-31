import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";
import type { PostDraft } from "./useKeptDraft";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { name?: string }) => values?.name ? `${key}:${values.name}` : key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
afterEach(cleanup);

const post = (id: string, over: Partial<ChannelPostView> = {}): ChannelPostView => ({ postId: id, subject: id, replyCount: 0, replies: [], post: { id: `m-${id}`, conversationId: id, sequence: 1, changeSequence: 1,
  senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText: id, importance: 0, event: null, reactions: [], sentAt: "2026-12-14T09:00:00Z", editedAt: null, isDeleted: false, replyTo: null,
  forwarded: null, mentions: [], attachments: [] }, ...over });
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, canReply: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn(), newestFirst: false, currentUserId: "me", posts: [] };

describe("who may reply to a post (T-987)", () => {
  it.each(["posts", "threads"] as const)("is chosen when writing it, for that post alone (%s layout)", async (layout) => {
    const onPost = vi.fn(async () => undefined);
    render(<ChannelPosts {...base} layout={layout} onPost={onPost} onReply={vi.fn()} />);
    const write = (text: string) => {
      if (layout === "posts") fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
      fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: text } });
    };
    const send = () => fireEvent.click(screen.getByRole("button", { name: layout === "posts" ? "posts.publish" : "posts.send" }));
    write("rules");
    fireEvent.click(screen.getByRole("button", { name: "posts.limitReplies" }));
    expect(screen.getByText("posts.repliesLimitedForMine")).toBeTruthy();
    send();
    await waitFor(() => expect(onPost).toHaveBeenLastCalledWith(null, "rules", null, [], [], expect.anything(), null, { repliesLimited: true }));
    await waitFor(() => expect(screen.queryByText("posts.repliesLimitedForMine")).toBeNull());
    write("lunch?");
    send();
    await waitFor(() => expect(onPost).toHaveBeenLastCalledWith(null, "lunch?", null, [], [], "lunch?"));
  });

  it("is said on the post, and only those who may get a reply box", () => {
    const posts = [post("open"), post("closed", { repliesLimited: true, youMayReply: false }), post("mine", { repliesLimited: true, youMayReply: true })];
    render(<ChannelPosts {...base} posts={posts} onPost={vi.fn()} onReply={vi.fn()} />);
    const reply = (name: string) => screen.getByRole("article", { name }).querySelector("[data-action='reply'], form.bc-post-reply");
    expect(reply("open")).toBeTruthy();
    expect(reply("closed")).toBeNull();
    expect(reply("mine")).toBeTruthy();
    expect(screen.getAllByText("posts.repliesLimited:ann")).toHaveLength(2);
  });

  it("shows in the thread too, which still opens", () => {
    render(<ChannelPosts {...base} layout="threads" posts={[post("closed", { repliesLimited: true, youMayReply: false })]} onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.openThread" }));
    expect(screen.getByText("posts.repliesLimited:ann")).toBeTruthy();
    expect(document.querySelector(".bc-thread-panel form")).toBeNull();
  });

  it("is kept with the draft", async () => {
    const save = vi.fn();
    const kept: PostDraft = { subject: "", text: "rules", html: "rules", repliesLimited: true };
    render(<ChannelPosts {...base} onPost={vi.fn()} onReply={vi.fn()} drafts={{ ready: true, of: (postId) => postId === null ? kept : null, save }} />);
    expect((await screen.findByRole("button", { name: "posts.limitReplies" })).getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(screen.getByRole("button", { name: "posts.limitReplies" }));
    await waitFor(() => expect(save).toHaveBeenCalledWith(null, expect.not.objectContaining({ repliesLimited: true })), { timeout: 2000 });
  });
});

describe("an important post (T-997)", () => {
  it.each(["posts", "threads"] as const)("is marked while writing, by button or Ctrl+Shift+I (%s layout)", async (layout) => {
    const onPost = vi.fn(async () => undefined);
    render(<ChannelPosts {...base} layout={layout} onPost={onPost} onReply={vi.fn()} />);
    if (layout === "posts") fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const box = screen.getByRole("textbox", { name: "posts.message" });
    fireEvent.change(box, { target: { value: "exam on Monday" } });
    const mark = screen.getByRole("button", { name: "posts.markImportant" });
    fireEvent.click(mark);
    expect(screen.getByRole("status").textContent).toContain("chat.importantLabel");
    fireEvent.keyDown(box, { code: "KeyI", key: "I", ctrlKey: true, shiftKey: true });
    expect(mark.getAttribute("aria-pressed")).toBe("false");
    fireEvent.keyDown(box, { code: "KeyI", key: "I", ctrlKey: true, shiftKey: true });
    fireEvent.click(screen.getByRole("button", { name: "posts.limitReplies" }));
    fireEvent.click(screen.getByRole("button", { name: layout === "posts" ? "posts.publish" : "posts.send" }));
    await waitFor(() => expect(onPost).toHaveBeenLastCalledWith(null, "exam on Monday", null, [], [], expect.anything(), null, { repliesLimited: true, importance: 1 }));
  });

  it("shows the mark on the post until it is deleted, and its writer changes it by editing", async () => {
    const onEdit = vi.fn(async () => undefined);
    const important = post("exam"); important.post.importance = 1;
    const mine = post("mine"); mine.post.senderId = "me";
    const { rerender } = render(<ChannelPosts {...base} posts={[important, mine]} onPost={vi.fn()} onReply={vi.fn()} onEdit={onEdit} />);
    expect(screen.getByRole("article", { name: "exam" }).textContent).toContain("chat.importantLabel");
    expect(screen.getByRole("article", { name: "mine" }).textContent).not.toContain("chat.importantLabel");
    fireEvent.click(screen.getByRole("button", { name: "posts.edit" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "posts.markImportant" }));
    fireEvent.click(screen.getByRole("button", { name: "posts.saveEdit" }));
    await waitFor(() => expect(onEdit).toHaveBeenCalledWith("mine", "m-mine", expect.anything(), expect.anything(), 1));
    rerender(<ChannelPosts {...base} posts={[{ ...important, post: { ...important.post, isDeleted: true } }]} onPost={vi.fn()} onReply={vi.fn()} />);
    expect(screen.queryByText("chat.importantLabel")).toBeNull();
  });
});

describe("writing a post in Markdown (T-1048)", () => {
  it("keeps the text, mentions the people chosen and is the same choice in every box", async () => {
    localStorage.removeItem("bc.composeMode");
    const onPost = vi.fn(async () => undefined);
    render(<ChannelPosts {...base} layout="threads" mentionItems={[{ id: "team", label: "Project" }]} onPost={onPost} onReply={vi.fn()} />);
    const box = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "posts.message" });
    fireEvent.change(box(), { target: { value: "<p><strong>Plan</strong></p>" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.markdown.toMarkdown" }));
    expect(box().value).toBe("**Plan**");
    expect(screen.queryByRole("button", { name: "composer.format.toggle" })).toBeNull();
    fireEvent.change(box(), { target: { value: "**Plan** @pro" } });
    fireEvent.keyDown(box(), { key: "Tab" });
    fireEvent.keyDown(box(), { key: "Enter", ctrlKey: true });
    await waitFor(() => expect(onPost).toHaveBeenCalled());
    expect(JSON.stringify(onPost.mock.calls[0])).toContain(JSON.stringify('<p><strong>Plan</strong> <span data-type="mention" data-id="team">@Project</span></p>'));
    expect(localStorage.getItem("bc.composeMode")).toBe("markdown");
    localStorage.removeItem("bc.composeMode");
  });
});
