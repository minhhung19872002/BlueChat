import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../chat/ClipRecorder", () => ({
  ClipRecorder: ({ onDone, onClose }: { onDone: (file: File) => void; onClose: () => void }) => (
    <div role="dialog" aria-label="clip.title"><button type="button" onClick={() => { onDone(new File(["x"], "video-clip.webm", { type: "video/webm" })); onClose(); }}>done</button></div>),
}));
afterEach(cleanup);

const message = (id: string): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText: "Hello", importance: 0,
  event: null, reactions: [], sentAt: "2026-11-29T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const posts: ChannelPostView[] = [{ postId: "p1", subject: "Plan", post: message("m1"), replyCount: 0, replies: [] }];
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn() };

describe("clips in channel compose boxes (T-463)", () => {
  it("attaches a recorded clip to a reply (Alt+Shift+E) and to a new post (its button)", async () => {
    const onUpload = vi.fn((_file: File) => Promise.resolve("file-1"));
    const onReply = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn().mockResolvedValue(undefined)} onReply={onReply} onUpload={onUpload} />);
    const post = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(post).getByRole("button", { name: "posts.reply" }));
    fireEvent.keyDown(within(post).getByRole("textbox"), { code: "KeyE", key: "E", altKey: true, shiftKey: true });
    fireEvent.click(within(post).getByRole("button", { name: "done" }));
    await waitFor(() => expect(onUpload).toHaveBeenCalledTimes(1));
    expect(onUpload.mock.calls[0]![0].name).toBe("video-clip.webm");
    expect(within(post).queryByRole("dialog", { name: "clip.title" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const form = document.querySelector<HTMLFormElement>("form.bc-post-new")!;
    fireEvent.click(within(form).getByRole("button", { name: "clip.title" }));
    fireEvent.click(within(form).getByRole("button", { name: "done" }));
    await waitFor(() => expect(onUpload).toHaveBeenCalledTimes(2));
  });

  it("offers no recorder where files cannot be attached", () => {
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    expect(screen.queryByRole("button", { name: "clip.title" })).toBeNull();
  });
});
