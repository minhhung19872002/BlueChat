import { MemoryRouter } from "react-router-dom";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { TFunction } from "i18next";
import type { ChatMessage } from "../../api/types";
import { toMessageView } from "./ChatPage";
import { ChatWorkspace } from "./ChatWorkspace";

vi.mock("../../api/client", () => ({ api: {} }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../../api/tus", () => ({ fileObjectUrl: () => Promise.resolve("blob:photo"), fileBlob: () => Promise.resolve(new Blob()) }));
vi.mock("../../store/session", () => ({ useSession: () => undefined }));
vi.mock("./RichEditor", () => import("./richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

const t = ((key: string, values?: Record<string, string>) => `${key} ${JSON.stringify(values ?? {})}`) as unknown as TFunction;
const base: ChatMessage = {
  id: "m1", conversationId: "c1", sequence: 3, changeSequence: 3, senderId: "me", clientMessageId: "x", kind: 0, bodyHtml: "",
  bodyText: "", importance: 0, event: null, reactions: [], sentAt: "2026-11-29T00:00:00Z", editedAt: null, isDeleted: false,
  replyTo: null, forwarded: null, mentions: [], attachments: [],
};

describe("chat messages", () => {
  it("offers the chat's own / commands in its composer: mute, hide, participants, meet now (T-114)", () => {
    const onListAction = vi.fn(); const onShowMembers = vi.fn(); const onCall = vi.fn(); const onSend = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "g", title: "Group", group: true }]} selectedId="g" messages={[]} onSend={onSend}
      onListAction={onListAction} onShowMembers={onShowMembers} onCall={onCall} />);
    const box = screen.getByRole("textbox", { name: "composer.label" });
    fireEvent.change(box, { target: { value: "/" } });
    const names = screen.getAllByRole("option").map((option) => option.querySelector("strong")!.textContent);
    expect(names).toEqual(expect.arrayContaining(["/mute", "/hide", "/participants", "/meetnow"]));
    fireEvent.click(screen.getByRole("button", { name: /\/meetnow/ }));
    expect(onCall).toHaveBeenCalledWith(true);
    fireEvent.change(box, { target: { value: "/hide" } });
    fireEvent.click(screen.getByRole("button", { name: /\/hide/ }));
    expect(onListAction).toHaveBeenCalledWith("g", "hide");
    expect(onSend).not.toHaveBeenCalled();
  });

  it("renders a system message from its event in the reader's language, naming the reader as you", () => {
    const view = toMessageView({ ...base, kind: 1, event: { type: "members.added", actorId: "me", userIds: ["u2", "u3"], title: null } }, "me", t, null, new Map([["u3", "Cara"]]));
    expect(view.system).toBe(true);
    expect(view.text).toBe('chat.system.membersAdded {"actor":"chat.you {}","people":"posts.someone {}, Cara","title":""}');
  });

  it("keeps an ordinary message as authored text", () => {
    const view = toMessageView({ ...base, senderId: "u2", bodyText: "hello" }, "me", t);
    expect(view.system).toBeUndefined();
    expect(view).toMatchObject({ author: "posts.someone {}", text: "hello", own: false });
  });

  it("shows a notice instead of the composer in a chat the user has left", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group", readOnlyNotice: "chat.left" }]} selectedId="c1"
      messages={[{ id: "n1", author: "", text: "notice", files: [], own: false, system: true }]} onSend={() => undefined} />);
    expect(screen.getByRole("status").textContent).toBe("chat.left");
    expect(screen.getByText("notice").className).toBe("bc-chat-notice");
    expect(screen.queryByRole("button", { name: "composer.send" })).toBeNull();
  });

  it("maps edits, deletion and reactions, marking the reader's own reaction", () => {
    const view = toMessageView({ ...base, editedAt: "2026-11-29T01:00:00Z", reactions: [{ emoji: "👍", userIds: ["u2", "me"] }] }, "me", t);
    expect(view).toMatchObject({ edited: true, deleted: false, reactions: [{ emoji: "👍", count: 2, mine: true }] });
  });

  it("edits inline, deletes and undoes own messages, and toggles reactions", async () => {
    const onEdit = vi.fn(); const onDelete = vi.fn(); const onRestore = vi.fn(); const onReact = vi.fn();
    const messages = [
      { id: "own", author: "you", text: "draft", files: [], own: true, edited: true, reactions: [{ emoji: "👍", count: 1, mine: true }] },
      { id: "gone", author: "you", text: "", files: [], own: true, deleted: true },
      { id: "theirs", author: "u2", text: "hi", files: [], own: false },
    ];
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={messages}
      onEdit={onEdit} onDelete={onDelete} onRestore={onRestore} onReact={onReact} />);
    expect(screen.getByText("chat.edited")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "chat.edit" })).toHaveLength(1);

    fireEvent.click(screen.getByRole("button", { name: "chat.edit" }));
    fireEvent.change(screen.getByRole("textbox", { name: "chat.editLabel" }), { target: { value: "final" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    expect(onEdit).toHaveBeenCalledWith("own", "final", "final", 0);

    fireEvent.click(await screen.findByRole("button", { name: "chat.delete" }));
    expect(onDelete).toHaveBeenCalledWith("own");
    expect(screen.getByText("chat.deleted")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.undo" }));
    expect(onRestore).toHaveBeenCalledWith("gone");

    fireEvent.click(screen.getByRole("button", { name: "chat.reactionLabel", pressed: true }));
    expect(onReact).toHaveBeenCalledWith("own", "👍", false);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.addReaction" })[1]!);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.reactWith" })[0]!);
    expect(onReact).toHaveBeenLastCalledWith("theirs", "👍", true);
  });

  it("puts the cursor where replying and editing happen, and says when a change was not saved (BUG-176)", async () => {
    const onEdit = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(undefined);
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[{ id: "own", author: "you", text: "draft", files: [], own: true }]}
      onSend={vi.fn()} onEdit={onEdit} onReply={vi.fn()} />);
    const message = document.querySelector<HTMLElement>(".bc-chat-message")!;
    message.focus();
    fireEvent.keyDown(message, { key: "r" });
    await vi.waitFor(() => expect(document.activeElement).toBe(screen.getByRole("textbox", { name: "composer.label" })));
    message.focus();
    fireEvent.keyDown(message, { key: "e" });
    const editor = screen.getByRole("textbox", { name: "chat.editLabel" });
    expect(document.activeElement).toBe(editor);
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    expect((await screen.findByRole("alert")).textContent).toBe("chat.editFailed");
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await vi.waitFor(() => expect(screen.queryByRole("textbox", { name: "chat.editLabel" })).toBeNull());
    expect(document.activeElement).toBe(message);
  });

  it("Enter saves an edited message, as it sends a new one (BUG-312); each message says when it was written (BUG-315)", async () => {
    const onEdit = vi.fn().mockResolvedValue(undefined);
    const view = toMessageView({ ...base, bodyText: "helo" }, "me", t);
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group" }]} selectedId="c1" messages={[view]} onSend={vi.fn()} onEdit={onEdit} />);
    expect(document.querySelector(".bc-chat-message time")?.getAttribute("datetime")).toBe(base.sentAt);
    fireEvent.click(screen.getByRole("button", { name: "chat.edit" }));
    const editor = screen.getByRole("textbox", { name: "chat.editLabel" });
    fireEvent.change(editor, { target: { value: "hello" } });
    fireEvent.keyDown(editor, { key: "Enter" });
    await vi.waitFor(() => expect(onEdit).toHaveBeenCalledWith("m1", "hello", expect.anything(), 0));
  });

  it("Sent or Seen is the last line of a message, under what it forwards and its reactions (BUG-322)", () => {
    const view = { ...toMessageView({ ...base, bodyText: "FYI", reactions: [{ emoji: "👍", userIds: ["u2"] }],
      forwarded: [{ conversationId: "c0", messageId: "f", senderId: "u3", sentAt: base.sentAt, bodyHtml: "x", bodyText: "the plan" }] }, "me", t), status: "seen" as const };
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group" }]} selectedId="c1" messages={[view]} onSend={vi.fn()} />, { wrapper: MemoryRouter });
    const receipt = screen.getByText("chat.seen");
    for (const above of [document.querySelector(".bc-chat-forwarded")!, document.querySelector(".bc-chat-reactions")!])
      expect(above.compareDocumentPosition(receipt) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it("offers no message actions in a chat the user has left", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Group", readOnlyNotice: "chat.left" }]} selectedId="c1"
      messages={[{ id: "own", author: "you", text: "old", files: [], own: true }]} onEdit={vi.fn()} onDelete={vi.fn()} onReact={vi.fn()} />);
    expect(screen.queryByRole("button", { name: "chat.edit" })).toBeNull();
    expect(screen.queryByRole("button", { name: "chat.addReaction" })).toBeNull();
  });

  it("maps a live quote and forwarded copies", () => {
    const view = toMessageView({ ...base, senderId: "u2", bodyText: "sure",
      replyTo: { id: "o", sequence: 1, senderId: "me", preview: "lunch?", isDeleted: false },
      forwarded: [{ conversationId: "c0", messageId: "f", senderId: "u3", sentAt: base.sentAt, bodyHtml: "x", bodyText: "x" }] }, "me", t);
    expect(view.quote).toEqual({ author: "chat.you {}", text: "lunch?", deleted: false });
    expect(view.forwarded).toEqual([{ author: "posts.someone {}", text: "x", source: { conversationId: "c0", messageId: "f", sentAt: base.sentAt } }]);
  });

  it("shares one image of a message to another chat with a note (T-542)", async () => {
    const onShareImage = vi.fn(() => Promise.resolve());
    const conversations = [{ id: "c1", title: "Chat" }, { id: "c2", title: "Other chat" }];
    const messages = [{ id: "m", author: "u2", text: "look", files: [], own: false,
      attachments: [{ fileId: "f1", name: "photo.png", size: 10, contentType: "image/png", inline: true }] }];
    render(<ChatWorkspace conversations={conversations} selectedId="c1" messages={messages} onShareImage={onShareImage} />);
    fireEvent.click(await screen.findByRole("button", { name: "files.shareImageTo" }));
    fireEvent.change(screen.getByRole("textbox", { name: "chat.forwardNote" }), { target: { value: " nice " } });
    fireEvent.click(screen.getByRole("button", { name: "chat.forwardSend" }));
    await vi.waitFor(() => expect(onShareImage).toHaveBeenCalledWith("f1", "c2", "nice"));
    await vi.waitFor(() => expect(screen.queryByRole("group", { name: "chat.forward" })).toBeNull());
  });

  it("replies, forwards, pins, saves and shows the pinned banner and saved list", async () => {
    const onReply = vi.fn(); const onForward = vi.fn(); const onPin = vi.fn(); const onSave = vi.fn(); const onUnpin = vi.fn();
    const onCancelReply = vi.fn(); const onUnsave = vi.fn(); const onSelect = vi.fn();
    const conversations = [{ id: "c1", title: "Chat" }, { id: "c2", title: "Other chat" }];
    const messages = [{ id: "m", author: "u2", text: "hello", files: [], own: false, quote: { author: "you", text: "hi", deleted: false } }];
    const { rerender } = render(<ChatWorkspace conversations={conversations} selectedId="c1" messages={messages}
      onReply={onReply} onForward={onForward} onPin={onPin} onSave={onSave} onUnpin={onUnpin}
      pinnedMessage={{ author: "u2", text: "agenda" }} replyingTo={{ author: "u2", text: "hello" }} onCancelReply={onCancelReply} />);
    expect(screen.getByText("hi").closest("blockquote")).toBeTruthy();
    expect(screen.getByText("agenda")).toBeTruthy();
    expect(screen.getByText("chat.replyingTo")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "chat.reply" }));
    expect(onReply).toHaveBeenCalledWith("m");
    fireEvent.click(screen.getByRole("button", { name: "chat.pinMessage" }));
    expect(onPin).toHaveBeenCalledWith("m");
    fireEvent.click(screen.getByRole("button", { name: "chat.saveMessage" }));
    expect(onSave).toHaveBeenCalledWith("m");
    fireEvent.click(screen.getByRole("button", { name: "chat.forward" }));
    expect((screen.getByRole("checkbox", { name: "chat.forwardPick" }) as HTMLInputElement).checked).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "chat.forwardNote" }), { target: { value: " see this " } });
    fireEvent.click(screen.getByRole("button", { name: "chat.forwardSend" }));
    await vi.waitFor(() => expect(onForward).toHaveBeenCalledWith([{ messageId: "m", fileIds: [] }], "c2", "see this"));
    await vi.waitFor(() => expect(screen.queryByRole("group", { name: "chat.forward" })).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "chat.unpinMessage" }));
    expect(onUnpin).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "chat.cancel" }));
    expect(onCancelReply).toHaveBeenCalled();

    rerender(<ChatWorkspace conversations={conversations} selectedId="c1" messages={messages} onToggleSaved={vi.fn()} onUnsave={onUnsave} onSelect={onSelect}
      saved={[{ id: "s1", conversationId: "c2", conversationTitle: "Other chat", author: "u2", text: "", deleted: true }]} />);
    expect(screen.getByText(/chat.savedDeleted/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.unsave" }));
    expect(onUnsave).toHaveBeenCalledWith("c2", "s1");
  });

  it("marks own messages sent or seen only when read receipts apply", () => {
    const own = { ...base, sequence: 4 };
    expect(toMessageView(own, "me", t, null).status).toBeUndefined();
    expect(toMessageView(own, "me", t, 3).status).toBe("sent");
    expect(toMessageView(own, "me", t, 4).status).toBe("seen");
    expect(toMessageView({ ...own, senderId: "u2" }, "me", t, 4).status).toBeUndefined();
  });

  it("shows a link preview as a safe external link", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[{ id: "m", author: "u2", text: "see https://example.com", files: [], own: false,
      preview: { url: "https://example.com/", title: "Example", description: "A page", siteName: "Example Site" } }]} />);
    const link = screen.getByRole("link", { name: /Example Site.*Example.*A page/ });
    expect(link.getAttribute("href")).toBe("https://example.com/");
    expect(link.getAttribute("rel")).toBe("noopener noreferrer nofollow");
    expect(link.getAttribute("target")).toBe("_blank");
  });

  it("jumps to the pinned message, lists who read an own message and sets importance when editing", async () => {
    const onJumpTo = vi.fn(); const onReadBy = vi.fn().mockResolvedValue(["Ann", "Bob"]); const onEdit = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" onJumpTo={onJumpTo} onReadBy={onReadBy} onEdit={onEdit}
      pinnedMessage={{ author: "Ann", text: "agenda", sequence: 4, id: "p" }}
      messages={[{ id: "m", author: "you", text: "hi", files: [], own: true, status: "seen" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.goToPinned" }));
    expect(onJumpTo).toHaveBeenCalledWith(4, "p");

    fireEvent.click(screen.getByRole("button", { name: "chat.seen" }));
    expect(await screen.findByText("chat.readBy")).toBeTruthy();
    expect(onReadBy).toHaveBeenCalledWith("m");

    fireEvent.click(screen.getByRole("button", { name: "chat.edit" }));
    fireEvent.change(screen.getByRole("combobox", { name: "composer.importance" }), { target: { value: "1" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await vi.waitFor(() => expect(onEdit).toHaveBeenCalledWith("m", "hi", "<p>hi</p>", 1));
  });

  it("forwards several picked messages in chat order and stops at five", async () => {
    const onForward = vi.fn();
    const messages = Array.from({ length: 6 }, (_, i) => ({ id: `m${i}`, author: "u2", text: `t${i}`, files: [], own: false }));
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }, { id: "c2", title: "Other" }]} selectedId="c1" messages={messages} onForward={onForward} />);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.forward" })[3]!);
    const boxes = screen.getAllByRole("checkbox", { name: "chat.forwardPick" }) as HTMLInputElement[];
    for (const index of [0, 1, 2, 5]) fireEvent.click(boxes[index]!);
    expect(boxes[4]!.disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "chat.forwardSend" }));
    await vi.waitFor(() => expect(onForward).toHaveBeenCalledWith(["m0", "m1", "m2", "m3", "m5"].map((messageId) => ({ messageId, fileIds: [] })), "c2", ""));
  });

  it("offers channels after the chats as places to forward to (T-024)", async () => {
    const onForward = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[{ id: "m1", author: "u2", text: "t", files: [], own: false }]}
      onForward={onForward} forwardChannels={[{ id: "channel:t1:ch1", title: "# General · Sales" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.forward" }));
    fireEvent.change(screen.getByRole("combobox", { name: "chat.forwardTo" }), { target: { value: "channel:t1:ch1" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.forwardSend" }));
    await vi.waitFor(() => expect(onForward).toHaveBeenCalledWith([{ messageId: "m1", fileIds: [] }], "channel:t1:ch1", ""));
  });

  it("filters saved messages by chats and channels and opens a channel message in its channel (T-027)", () => {
    const onWhere = vi.fn();
    const open = vi.fn();
    const unsave = vi.fn();
    const onSelect = vi.fn();
    const onUnsave = vi.fn();
    const saved = [
      { id: "s1", conversationId: "p1", conversationTitle: "# General · Sales", author: "Ann", text: "plan", deleted: false, open, unsave },
      { id: "s2", conversationId: "c1", conversationTitle: "Chat", author: "Bo", text: "hi", deleted: false },
    ];
    render(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} saved={saved} onToggleSaved={vi.fn()} onSelect={onSelect} onUnsave={onUnsave}
      savedWhere="All" onSavedWhereChange={onWhere} />);
    expect(screen.getByRole("radio", { name: "chat.savedWhereAll" }).getAttribute("aria-checked")).toBe("true");
    fireEvent.click(screen.getByRole("radio", { name: "chat.savedWhereChannels" }));
    expect(onWhere).toHaveBeenCalledWith("Channels");
    fireEvent.click(screen.getByText("# General · Sales"));
    expect(open).toHaveBeenCalled();
    expect(onSelect).not.toHaveBeenCalled();
    const unsaves = screen.getAllByRole("button", { name: "chat.unsave" });
    fireEvent.click(unsaves[0]!);
    expect(unsave).toHaveBeenCalled();
    fireEvent.click(unsaves[1]!);
    expect(onUnsave).toHaveBeenCalledWith("c1", "s2");
  });

  it("offers more saved messages when the list has another page", () => {
    const onLoadMoreSaved = vi.fn();
    const saved = [{ id: "s1", conversationId: "c1", conversationTitle: "Chat", author: "Ann", text: "keep", deleted: false }];
    const { rerender } = render(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} saved={saved} onToggleSaved={vi.fn()} hasMoreSaved onLoadMoreSaved={onLoadMoreSaved} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.savedMore" }));
    expect(onLoadMoreSaved).toHaveBeenCalled();
    rerender(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} saved={saved} onToggleSaved={vi.fn()} hasMoreSaved={false} onLoadMoreSaved={onLoadMoreSaved} />);
    expect(screen.queryByRole("button", { name: "chat.savedMore" })).toBeNull();
  });

  it("moves a pinned chat up or down among the pins", () => {
    const onMovePinned = vi.fn();
    const conversations = [{ id: "a", title: "A", pinned: true }, { id: "b", title: "B", pinned: true }, { id: "c", title: "C" }];
    render(<ChatWorkspace conversations={conversations} selectedId={null} messages={[]} onListAction={vi.fn()} onMovePinned={onMovePinned} />);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[0]!);
    // The first pin can only go down.
    expect(screen.queryByRole("menuitem", { name: "chat.pinUp" })).toBeNull();
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.pinDown" }));
    expect(onMovePinned).toHaveBeenCalledWith("a", 1);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[2]!);
    expect(screen.queryByRole("menuitem", { name: "chat.pinUp" })).toBeNull();
  });

  it("offers removing a chat's history only on one-on-one chats (T-478)", () => {
    const onListAction = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Ann", direct: true }, { id: "g", title: "Desk", group: true }]} selectedId={null} messages={[]}
      onListAction={onListAction} />);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[1]!);
    expect(screen.queryByRole("menuitem", { name: "chat.removeHistory" })).toBeNull();
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[0]!);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.removeHistory" }));
    expect(onListAction).toHaveBeenCalledWith("a", "removeHistory");
  });

  it("blocks and unblocks from the chat list's More options (T-743)", () => {
    const onListAction = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Ann", direct: true, blockable: true }, { id: "b", title: "Ben", direct: true, externalRequest: "blocked" },
      { id: "c", title: "Cam", direct: true }]} selectedId={null} messages={[]} onListAction={onListAction} />);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[2]!);
    expect(screen.queryByRole("menuitem", { name: "chat.externalRequest.block" })).toBeNull();
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[0]!);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.externalRequest.block" }));
    expect(onListAction).toHaveBeenCalledWith("a", "block");
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[1]!);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.externalRequest.unblock" }));
    expect(onListAction).toHaveBeenCalledWith("b", "unblock");
  });

  it("finds hidden chats by searching and unhides them", () => {
    const onUnhide = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }]} selectedId={null} messages={[]}
      hiddenChats={[{ id: "h", title: "Old project" }]} onUnhide={onUnhide} />);
    expect(screen.queryByRole("group", { name: "chat.hiddenChats" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "chat.search" }), { target: { value: "old" } });
    fireEvent.click(screen.getByRole("button", { name: "chat.unhideChat" }));
    expect(onUnhide).toHaveBeenCalledWith("h");
  });

  it("reorders pins by dragging one onto another", () => {
    const onReorderPinned = vi.fn();
    const conversations = [{ id: "a", title: "A", pinned: true }, { id: "b", title: "B", pinned: true }, { id: "c", title: "C", pinned: true }];
    const { container } = render(<ChatWorkspace conversations={conversations} selectedId={null} messages={[]} onReorderPinned={onReorderPinned} />);
    const rows = [...container.querySelectorAll(".bc-chat-conversation-row")];
    const dataTransfer = { effectAllowed: "", setData: vi.fn() };
    fireEvent.dragStart(rows[0]!, { dataTransfer });
    fireEvent.dragOver(rows[2]!, { dataTransfer });
    fireEvent.drop(rows[2]!, { dataTransfer });
    expect(onReorderPinned).toHaveBeenCalledWith(["b", "c", "a"]);
    fireEvent.dragStart(rows[2]!, { dataTransfer });
    fireEvent.drop(rows[0]!, { dataTransfer });
    expect(onReorderPinned).toHaveBeenLastCalledWith(["c", "a", "b"]);
  });

  it("moves a chat into a section by dropping it there, and out again", () => {
    const onSectionAction = vi.fn();
    const conversations = [{ id: "a", title: "A" }, { id: "b", title: "B" }];
    const { container, rerender } = render(<ChatWorkspace conversations={conversations} selectedId={null} messages={[]}
      sections={[{ id: "s", name: "Work", conversationIds: [] }]} onSectionAction={onSectionAction} />);
    const dataTransfer = { effectAllowed: "", setData: vi.fn() };
    fireEvent.dragStart(container.querySelectorAll(".bc-chat-conversation-row")[0]!, { dataTransfer });
    fireEvent.drop(screen.getByRole("group", { name: "Work" }), { dataTransfer });
    expect(onSectionAction).toHaveBeenCalledWith({ type: "assign", conversationId: "a", sectionId: "s" });

    rerender(<ChatWorkspace conversations={conversations} selectedId={null} messages={[]}
      sections={[{ id: "s", name: "Work", conversationIds: ["a"] }]} onSectionAction={onSectionAction} />);
    fireEvent.dragStart(container.querySelector(".bc-chat-custom-section .bc-chat-conversation-row")!, { dataTransfer });
    fireEvent.drop(container.querySelector(".bc-chat-plain-list")!, { dataTransfer });
    expect(onSectionAction).toHaveBeenLastCalledWith({ type: "assign", conversationId: "a", sectionId: null });
  });

  it("reorders chats inside a section by dragging one onto another", () => {
    const onSectionAction = vi.fn();
    const conversations = [{ id: "a", title: "A" }, { id: "b", title: "B" }, { id: "c", title: "C" }];
    const { container } = render(<ChatWorkspace conversations={conversations} selectedId={null} messages={[]}
      sections={[{ id: "s", name: "Work", conversationIds: ["a", "b", "c"] }]} onSectionAction={onSectionAction} />);
    const rows = [...container.querySelectorAll(".bc-chat-custom-section .bc-chat-conversation-row")];
    const dataTransfer = { effectAllowed: "", setData: vi.fn() };
    fireEvent.dragStart(rows[2]!, { dataTransfer });
    fireEvent.drop(rows[0]!, { dataTransfer });
    expect(onSectionAction).toHaveBeenCalledTimes(1);
    expect(onSectionAction).toHaveBeenCalledWith({ type: "order", sectionId: "s", conversationIds: ["c", "a", "b"] });
  });

  it("shows the muted mark instead of the chat image for a muted chat", () => {
    const { container } = render(<ChatWorkspace conversations={[{ id: "m", title: "Quiet", muted: true, imageVersion: "v1" }]} selectedId={null} messages={[]} />);
    expect(container.querySelector(".bc-chat-avatar .anticon-muted")).toBeTruthy();
    expect(container.querySelector(".bc-chat-avatar img")).toBeNull();
  });

  it("reorders sections by dragging a heading onto another", () => {
    const onSectionAction = vi.fn();
    const { container } = render(<ChatWorkspace conversations={[{ id: "a", title: "A" }]} selectedId={null} messages={[]} onSectionAction={onSectionAction}
      sections={[{ id: "s1", name: "One", conversationIds: [] }, { id: "s2", name: "Two", conversationIds: [] }, { id: "s3", name: "Three", conversationIds: [] }]} />);
    const heads = [...container.querySelectorAll(".bc-chat-section-head")];
    const dataTransfer = { effectAllowed: "", setData: vi.fn() };
    fireEvent.dragStart(heads[0]!, { dataTransfer });
    fireEvent.drop(heads[2]!, { dataTransfer });
    expect(onSectionAction).toHaveBeenCalledTimes(1);
    expect(onSectionAction).toHaveBeenCalledWith({ type: "reorder", ids: ["s2", "s3", "s1"] });
  });

  it("announces an urgent message while the Files tab is open", () => {
    render(<ChatWorkspace conversations={[{ id: "c1", title: "Chat" }]} selectedId="c1" messages={[]} tab="files" onTabChange={vi.fn()}
      tabContent={<p>files</p>} urgentAlert={{ conversationId: "c2", text: "Urgent from Ann" }} />);
    expect(screen.getByRole("alert").textContent).toContain("Urgent from Ann");
    expect(screen.getByRole("tab", { name: "chat.tab.chat" }).getAttribute("aria-controls")).toBe("bc-tabpanel-chat");
  });

  it("moves a chat within its section from the menu", () => {
    const onSectionAction = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "A" }, { id: "b", title: "B" }]} selectedId={null} messages={[]} onListAction={vi.fn()}
      sections={[{ id: "s", name: "Work", conversationIds: ["a", "b"] }]} onSectionAction={onSectionAction} />);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.moreOptions" })[0]!);
    expect(screen.queryByRole("menuitem", { name: "chat.pinUp" })).toBeNull();
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.pinDown" }));
    expect(onSectionAction).toHaveBeenCalledWith({ type: "order", sectionId: "s", conversationIds: ["b", "a"] });
  });
});
