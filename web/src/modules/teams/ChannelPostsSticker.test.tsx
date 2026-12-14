import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../../api/stickers", async (original) => ({
  ...(await original<typeof import("../../api/stickers")>()),
  stickerImage: () => Promise.resolve("blob:sticker"),
  useStickers: () => ({ enabled: true, canUpload: false, stickers: [{ id: "s1", name: "Wave", key: "sticker:s1", createdBy: null, canDelete: false }] }),
}));
afterEach(cleanup);

const message = (id: string): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText: "Hello", importance: 0,
  event: null, reactions: [], sentAt: "2026-11-29T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const posts: ChannelPostView[] = [{ postId: "p1", subject: "Plan", post: message("m1"), replyCount: 0, replies: [] }];
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn() };
const html = '<p><span data-type="sticker" data-id="sticker:s1">Wave</span></p>';

describe("stickers in channel compose boxes (T-449)", () => {
  it("sends a picked sticker at once as a reply, and as a new post", async () => {
    const onReply = vi.fn().mockResolvedValue(undefined);
    const onPost = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={onPost} onReply={onReply} />);
    const post = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(post).getByRole("button", { name: "posts.reply" }));
    fireEvent.click(within(post).getByRole("button", { name: "sticker.title" }));
    fireEvent.click(await within(post).findByRole("button", { name: "sticker.send" }));
    await waitFor(() => expect(onReply).toHaveBeenCalledWith("p1", "Wave", html));
    await waitFor(() => expect(within(post).queryByRole("dialog", { name: "sticker.title" })).toBeNull());

    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const form = document.querySelector<HTMLFormElement>("form.bc-post-new")!;
    fireEvent.click(within(form).getByRole("button", { name: "sticker.title" }));
    fireEvent.click(await within(form).findByRole("button", { name: "sticker.send" }));
    await waitFor(() => expect(onPost).toHaveBeenCalledWith(null, "Wave", null, [], [], html));
  });
});
