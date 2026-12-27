import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import type { ChatMessage } from "../../api/types";
import { ChannelPosts, type ChannelPostView } from "./ChannelPosts";

vi.mock("../../api/client", async () => ({ ApiError: (await import("../../api/errors")).ApiError, api: {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, unknown>) => values ? `${key} ${Object.values(values).join("/")}` : key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
vi.mock("../../api/tus", () => ({ fileObjectUrl: () => Promise.resolve("blob:x"), fileBlob: vi.fn() }));
afterEach(cleanup);

const message = (id: string, bodyText: string, extra: Partial<ChatMessage> = {}): ChatMessage => ({
  id, conversationId: "p", sequence: 2, changeSequence: 1, senderId: "ann", clientMessageId: id, kind: 0, bodyHtml: "", bodyText, importance: 0, event: null,
  reactions: [], sentAt: "2026-12-26T08:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [], ...extra,
});
const file = { fileId: "f1", name: "plan.txt", size: 3, contentType: "text/plain", inline: false };
const posts: ChannelPostView[] = [
  { postId: "p1", subject: "Plan", post: message("m1", "First post"), replyCount: 5, replies: [message("r1", "Reply", { attachments: [file] }), message("r2", "", { isDeleted: true }),
    message("r3", "", { attachments: [file] }), ...["r4", "r5", "r6", "r7"].map((id) => message(id, id))] },
  { postId: "p2", subject: "Closed", post: message("m2", "Stays here"), replyCount: 0, replies: [], forwardingOff: true },
];
const forwardWith = (onSend = vi.fn().mockResolvedValue(undefined)) => ({ onStart: vi.fn(), onSend,
  targets: [{ id: "c1", title: "Ben" }, { id: "channel:t2:k2", title: "# News · Sales" }] });
const show = (props: Partial<React.ComponentProps<typeof ChannelPosts>>) => render(<ChannelPosts loading={false} nameOf={(id) => id.toUpperCase()} formatTime={() => "today"} canPost
  onShowAllReplies={vi.fn()} onOrderChange={vi.fn()} newestFirst onPost={vi.fn()} onReply={vi.fn()} posts={posts} {...props} />, { wrapper: MemoryRouter });
const block = (id: string) => within(document.getElementById(`bc-post-msg-${id}`)!);

describe("forwarding from a channel (T-980)", () => {
  it("offers it on posts and replies with text or files (T-1011), not on deleted ones or where forwarding is off", () => {
    const view = show({ forward: forwardWith() });
    for (const id of ["m1", "r1", "r3"]) expect(block(id).getByRole("button", { name: "chat.forward" })).toBeTruthy();
    for (const id of ["r2", "m2"]) expect(document.getElementById(`bc-post-msg-${id}`)!.querySelector("[data-action='forward']")).toBeNull();
    view.unmount();
    show({});
    expect(screen.queryByRole("button", { name: "chat.forward" })).toBeNull();
  });

  it("sends the chosen messages with a note to the chosen place, with their files (T-1011)", async () => {
    const forward = forwardWith();
    show({ forward });
    fireEvent.click(block("m1").getByRole("button", { name: "chat.forward" }));
    expect(forward.onStart).toHaveBeenCalled();
    const bar = within(screen.getByRole("group", { name: "chat.forward" }));
    expect(bar.queryByText(/chat.forwardFiles/)).toBeNull();
    // Only what may go can be chosen.
    expect(document.querySelectorAll("#bc-post-msg-m2 input, #bc-post-msg-r2 input")).toHaveLength(0);
    fireEvent.click(block("r1").getByRole("checkbox", { name: "chat.forwardPick" }));
    expect(bar.getByText(/chat.forwardFiles/)).toBeTruthy();
    fireEvent.change(bar.getByRole("combobox"), { target: { value: "channel:t2:k2" } });
    fireEvent.change(bar.getByRole("textbox"), { target: { value: " look " } });
    fireEvent.click(bar.getByRole("button", { name: "chat.forwardSend" }));
    await waitFor(() => expect(forward.onSend).toHaveBeenCalledWith([{ conversationId: "p1", messageId: "m1", fileIds: [] }, { conversationId: "p1", messageId: "r1", fileIds: [file.fileId] }], "channel:t2:k2", "look"));
    await waitFor(() => expect(screen.queryByRole("group", { name: "chat.forward" })).toBeNull());
  });

  it("starts with the forward key, stops at five, and can be left", () => {
    show({ forward: forwardWith(), layout: "posts" });
    const first = document.getElementById("bc-post-msg-m1")!;
    first.focus();
    fireEvent.keyDown(first, { key: "f" });
    for (const id of ["r1", "r4", "r5", "r6"]) fireEvent.click(block(id).getByRole("checkbox"));
    expect(screen.getByText("chat.forwardCount 5/5")).toBeTruthy();
    expect((block("r7").getByRole("checkbox") as HTMLInputElement).disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "chat.cancel" }));
    expect(screen.queryByRole("checkbox", { name: "chat.forwardPick" })).toBeNull();
  });

  it("keeps the choice and says why when the server refuses", async () => {
    show({ forward: forwardWith(vi.fn().mockRejectedValue(new ApiError(403, "team_label_forwarding_off", "The label forbids it"))) });
    fireEvent.click(block("m1").getByRole("button", { name: "chat.forward" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.forwardSend" }));
    expect((await screen.findByRole("alert")).textContent).toBe("The label forbids it");
    expect((block("m1").getByRole("checkbox") as HTMLInputElement).checked).toBe(true);
  });

  it("drops a message that is deleted while choosing", () => {
    const props = { forward: forwardWith(), loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn(),
      newestFirst: true, onPost: vi.fn(), onReply: vi.fn() };
    const view = render(<ChannelPosts {...props} posts={posts} />);
    fireEvent.click(block("m1").getByRole("button", { name: "chat.forward" }));
    view.rerender(<ChannelPosts {...props} posts={[{ ...posts[0]!, post: message("m1", "", { isDeleted: true }) }]} />);
    expect((screen.getByRole("button", { name: "chat.forwardSend" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it("shows what was forwarded into the channel, with its writer and headline (BUG-280)", () => {
    const copy = { conversationId: "x", messageId: "y", senderId: "stranger", sentAt: "2026-12-26T07:00:00Z", bodyHtml: "", bodyText: "The figures", senderName: "Chi", subject: "Quarter" };
    show({ posts: [{ postId: "p3", subject: null, replyCount: 0, replies: [], post: message("m3", "", { forwarded: [copy, { ...copy, senderId: "ann", senderName: "Printer", byApp: true, subject: null }] }) }], currentUserId: "ann" });
    expect(screen.getByText("chat.forwardedFrom Chi")).toBeTruthy();
    expect(screen.getByText("Quarter")).toBeTruthy();
    expect(screen.getAllByText("The figures")).toHaveLength(2);
    expect(screen.getByText("chat.forwardedFrom Printer")).toBeTruthy();
  });
});
