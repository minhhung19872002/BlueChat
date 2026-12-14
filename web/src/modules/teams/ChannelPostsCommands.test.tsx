import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
const { chooseStatus } = vi.hoisted(() => ({ chooseStatus: vi.fn().mockResolvedValue(undefined) }));
vi.mock("../../presence/StatusMenu", () => ({ chooseStatus }));
vi.mock("../chat/ClipRecorder", () => ({ ClipRecorder: () => <div role="dialog" aria-label="clip.title" /> }));
afterEach(cleanup);

const message = (id: string): ChatMessage => ({
  id, conversationId: "p", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText: "Hello", importance: 0,
  event: null, reactions: [], sentAt: "2026-11-29T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const posts: ChannelPostView[] = [{ postId: "p1", subject: "Plan", post: message("m1"), replyCount: 0, replies: [] }];
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn() };

describe("\"/\" commands in channel compose boxes (T-467)", () => {
  it("lists them, runs a picked or sent one instead of posting, and offers /record where files go", () => {
    const onPost = vi.fn().mockResolvedValue(undefined);
    const onReply = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPosts {...base} posts={posts} newestFirst onPost={onPost} onReply={onReply} onUpload={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    const form = document.querySelector<HTMLFormElement>("form.bc-post-new")!;
    const box = within(form).getByRole("textbox", { name: "posts.message" });
    fireEvent.change(box, { target: { value: "/b" } });
    const list = within(form).getByRole("listbox", { name: "composer.commands" });
    expect(within(list).getAllByRole("button").map((b) => b.textContent)).toEqual(["/brbsearch.command.brb", "/busysearch.command.busy"]);
    fireEvent.change(box, { target: { value: "/busy" } });
    fireEvent.submit(form);
    expect(chooseStatus).toHaveBeenCalledWith(1);
    expect(onPost).not.toHaveBeenCalled();
    expect((box as HTMLTextAreaElement).value).toBe("");

    const post = screen.getByRole("article", { name: "Plan" });
    fireEvent.click(within(post).getByRole("button", { name: "posts.reply" }));
    fireEvent.change(within(post).getByRole("textbox"), { target: { value: "/rec" } });
    fireEvent.click(within(post).getByRole("button", { name: /\/record/ }));
    expect(within(post).getByRole("dialog", { name: "clip.title" })).toBeTruthy();
    expect(onReply).not.toHaveBeenCalled();
  });
});
