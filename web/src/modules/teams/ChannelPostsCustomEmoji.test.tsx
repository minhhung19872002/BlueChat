import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../../api/customEmojis", () => ({
  addCustomEmoji: vi.fn(), deleteCustomEmoji: vi.fn(),
  isCustomEmoji: (value: string) => value.startsWith("custom:"),
  customEmojiImage: () => Promise.resolve("blob:emoji"),
  useCustomEmojis: (enabled = true) => enabled ? { enabled: true, canUpload: false,
    emojis: [{ id: "e1", name: "party-cat", key: "custom:e1", createdBy: null, canDelete: false }] } : null,
}));
afterEach(cleanup);

const message = (id: string): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText: "Hello", importance: 0,
  event: null, reactions: [], sentAt: "2026-11-29T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const posts: ChannelPostView[] = [{ postId: "p1", subject: "Plan", post: message("m1"), replyCount: 0, replies: [] }];

describe("channel compose boxes and the organisation's emojis (T-448)", () => {
  it("puts one in a reply as in a chat's box", async () => {
    render(<ChannelPosts loading={false} nameOf={(id) => id} formatTime={() => "today"} canPost onShowAllReplies={vi.fn()} onOrderChange={vi.fn()}
      posts={posts} newestFirst onPost={vi.fn()} onReply={vi.fn()} />);
    const post = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(post).getByRole("button", { name: "posts.reply" }));
    fireEvent.click(within(post).getByRole("button", { name: "composer.chooseEmoji" }));
    fireEvent.click(await within(post).findByRole("button", { name: "emoji.group.custom" }));
    fireEvent.click(within(post).getByRole("button", { name: ":party-cat:" }));
    expect((within(post).getByRole("textbox", { name: "posts.replyLabel" }) as HTMLTextAreaElement).value).toContain("party-cat");
  });
});
