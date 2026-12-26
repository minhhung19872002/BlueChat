import { MemoryRouter } from "react-router-dom";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, onTestFinished, vi } from "vitest";
import ChatPage, { ChannelEntry, TeamsAndChannels, applyChangedNewest, applyNewMessage, toMessageView } from "./ChatPage";

const { api } = vi.hoisted(() => ({
  api: {
    selfConversation: vi.fn(),
    conversations: vi.fn(),
    messages: vi.fn(),
    sendMessage: vi.fn(),
    markConversationRead: vi.fn(),
    notifyTyping: vi.fn(),
    pinnedMessage: vi.fn().mockResolvedValue(null),
    drafts: vi.fn().mockResolvedValue([]),
    sections: vi.fn().mockResolvedValue([]),
    members: vi.fn().mockResolvedValue([]),
    chatTabs: vi.fn().mockResolvedValue([]),
    linkPreview: vi.fn().mockResolvedValue(null),
    changes: vi.fn().mockResolvedValue({ messages: [], hasMore: false, changeCursor: 0 }),
    search: vi.fn().mockResolvedValue([]),
    scheduled: vi.fn().mockResolvedValue([]),
    chatFiles: vi.fn().mockResolvedValue([]),
    saveDraft: vi.fn().mockResolvedValue(null),
    receipts: vi.fn().mockResolvedValue({ available: false, seenUpTo: null }),
    savedMessages: vi.fn().mockResolvedValue([]),
    saveSettings: vi.fn(),
    people: vi.fn().mockResolvedValue([]),
    directConversation: vi.fn(),
    groupConversation: vi.fn(),
    addExternalMember: vi.fn(),
    allConversations: vi.fn().mockResolvedValue([]),
    unhideConversation: vi.fn(),
  },
}));

vi.mock("../../api/client", () => ({ api }));
const tus = vi.hoisted(() => ({ uploadFile: vi.fn() }));
vi.mock("../../api/tus", () => ({ uploadFile: tus.uploadFile, fileObjectUrl: vi.fn() }));
const { live } = vi.hoisted(() => ({ live: new Set<(event: { id: string; type: string; payload: unknown }) => void>() }));
vi.mock("../../realtime/gateway", () => ({ onEvent: (handler: (event: { id: string; type: string; payload: unknown }) => void) => { live.add(handler); return () => live.delete(handler); } }));
const session = vi.hoisted(() => ({ me: { userId: "me" } as Record<string, unknown>, settings: {} as Record<string, unknown>,
  setSettings: (settings: Record<string, unknown>) => { session.settings = settings; } }));
vi.mock("../../store/session", () => ({
  useSession: Object.assign((select: (state: { me: Record<string, unknown> }) => unknown) => select(session), { getState: () => session }),
}));
vi.mock("./RichEditor", () => import("./richEditorStub"));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

describe("chat page", () => {
  it("creates the self conversation, sends through the API and offers attachments", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 0, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.sendMessage.mockResolvedValue({ id: "message-1", conversationId: "self", sequence: 1, changeSequence: 1, senderId: "me",
      clientMessageId: "c", kind: 0, bodyHtml: "A note", bodyText: "A note", importance: 0, event: null, reactions: [],
      sentAt: "2026-11-29T00:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    api.notifyTyping.mockResolvedValue({});
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);

    await screen.findByRole("heading", { name: "chat.self" });
    expect(api.selfConversation).toHaveBeenCalledOnce();
    await waitFor(() => expect(api.messages).toHaveBeenCalledWith("self", { before: Number.MAX_SAFE_INTEGER, limit: 50 }));
    expect(screen.getByRole("button", { name: "composer.chooseFile" })).toBeTruthy();

    fireEvent.change(screen.getByRole("textbox", { name: "composer.label" }), { target: { value: "A note" } });
    await waitFor(() => expect(api.notifyTyping).toHaveBeenCalledWith("self"));
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await waitFor(() => expect(api.sendMessage).toHaveBeenCalledWith("self", expect.any(String), "A note", { html: "A note", draftRevision: expect.any(Number) }));
  });

  it("sends files in the background: the box is free at once, the message goes when its files are in, a failure can be tried again (T-314)", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 0, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    api.notifyTyping.mockResolvedValue({});
    api.sendMessage.mockResolvedValue({ id: "m", conversationId: "self", sequence: 1, changeSequence: 1, senderId: "me", clientMessageId: "c", kind: 0,
      bodyHtml: "", bodyText: "report", importance: 0, event: null, reactions: [], sentAt: "2026-12-13T00:00:00Z", editedAt: null, isDeleted: false,
      replyTo: null, forwarded: null, mentions: [], attachments: [] });
    let finish: (id: string) => void = () => undefined;
    tus.uploadFile.mockImplementationOnce(() => Promise.reject(new Error("network")))
      .mockImplementationOnce(() => new Promise((resolve) => { finish = resolve; }));
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "chat.self" });
    fireEvent.change(screen.getByLabelText("composer.files"), { target: { files: [new File(["abc"], "report.pdf")] } });
    fireEvent.change(screen.getByRole("textbox", { name: "composer.label" }), { target: { value: "report" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));

    // The first try fails: the message waits with a retry, and the box is already empty and free.
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(screen.getByText("chat.uploadFailed")).toBeTruthy();
    expect((screen.getByRole("textbox", { name: "composer.label" }) as HTMLTextAreaElement).value).toBe("");
    expect(api.sendMessage).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "chat.uploadRetry" }));
    expect(await screen.findByText("chat.uploadingFiles")).toBeTruthy();
    const leave = () => { const event = new Event("beforeunload", { cancelable: true }); window.dispatchEvent(event); return event.defaultPrevented; };
    expect(leave()).toBe(true); // closing the page now would lose the files
    finish("file-9");
    await waitFor(() => expect(api.sendMessage).toHaveBeenCalledWith("self", expect.any(String), "report", expect.objectContaining({ attachmentIds: ["file-9"] })));
    await waitFor(() => expect(screen.queryByText("chat.uploadingFiles")).toBeNull());
    expect(leave()).toBe(false);
  });

  it("names an attendee whose name a meeting chat hides as an attendee in the preview (T-508)", async () => {
    window.history.replaceState(null, "", "/chat");
    session.settings = {};
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null },
      { ...row, id: "forum", type: 1, title: "Forum", lastSenderId: "stand-in", lastSenderName: "", lastPreview: "A question" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("Forum")).toBeTruthy();
    // Without a name the preview would be the text alone; it names the stand-in instead.
    expect(await screen.findByText("chat.previewFrom")).toBeTruthy();
    expect(screen.queryByText("A question")).toBeNull();
  });

  it("on a phone opens on the list and reads a chat only once it is chosen, and not after going back (BUG-182)", async () => {
    window.history.replaceState(null, "", "/chat");
    session.settings = {};
    vi.stubGlobal("matchMedia", () => ({ matches: true, addEventListener: () => undefined, removeEventListener: () => undefined }));
    onTestFinished(() => { vi.unstubAllGlobals(); });
    api.messages.mockClear();
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 1, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "forum", type: 1, title: "Forum" }, { ...row, id: "self", type: 2, title: null }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    const forum = (await screen.findByText("Forum")).closest("button")!;
    expect(screen.queryByRole("heading", { name: "Forum" })).toBeNull();
    expect(api.messages).not.toHaveBeenCalled();
    fireEvent.click(forum);
    expect(await screen.findByRole("heading", { name: "Forum" })).toBeTruthy();
    await waitFor(() => expect(api.messages).toHaveBeenCalled());
    fireEvent.click(screen.getByRole("button", { name: "chat.back" }));
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Forum" })).toBeNull());
    await waitFor(() => expect(document.activeElement).toBe(screen.getByText("Forum").closest("button")));
  });

  it("a chat left open in a hidden page is not read until the page is looked at (BUG-317)", async () => {
    window.history.replaceState(null, "", "/chat");
    session.settings = {};
    let state = "hidden";
    const look = vi.spyOn(document, "visibilityState", "get").mockImplementation(() => state as DocumentVisibilityState);
    onTestFinished(() => { look.mockRestore(); });
    api.markConversationRead.mockClear();
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 1, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "forum", type: 1, title: "Forum" }, { ...row, id: "self", type: 2, title: null }]);
    api.messages.mockResolvedValue({ messages: [{ id: "m7", conversationId: "forum", sequence: 7, changeSequence: 7, senderId: "other", clientMessageId: "c", kind: 0,
      bodyHtml: "", bodyText: "are you there?", importance: 0, event: null, reactions: [], sentAt: "2026-12-26T00:00:00Z", editedAt: null, isDeleted: false,
      replyTo: null, forwarded: null, mentions: [], attachments: [] }], hasMore: false, lastSequence: 7, changeCursor: 7, newestSequence: 7 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 7 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("are you there?")).toBeTruthy();
    expect(api.markConversationRead).not.toHaveBeenCalled();
    state = "visible";
    act(() => { document.dispatchEvent(new Event("visibilitychange")); });
    await waitFor(() => expect(api.markConversationRead).toHaveBeenCalledWith("forum", 7));
  });

  it("opens the chat just made on a phone (BUG-214)", async () => {
    window.history.replaceState(null, "", "/chat");
    session.settings = {};
    vi.stubGlobal("matchMedia", () => ({ matches: true, addEventListener: () => undefined, removeEventListener: () => undefined }));
    onTestFinished(() => { vi.unstubAllGlobals(); });
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    api.people.mockResolvedValue([{ userId: "u-an", displayName: "An", email: "an@x.test" }]);
    api.directConversation.mockResolvedValue({ id: "with-an" });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    fireEvent.click(await screen.findByRole("button", { name: "people.newChat" }));
    fireEvent.change(await screen.findByLabelText("people.to"), { target: { value: "An" } });
    fireEvent.click(within(await screen.findByRole("option", { name: /An/ })).getByRole("button"));
    expect(api.directConversation).not.toHaveBeenCalled(); // not before the first message (T-993)
    api.conversations.mockResolvedValue([{ ...row, id: "with-an", type: 0, title: "An" }, { ...row, id: "self", type: 2, title: null }]);
    fireEvent.change(screen.getByRole("textbox", { name: "composer.label" }), { target: { value: "Hi An" } });
    fireEvent.keyDown(screen.getByRole("textbox", { name: "composer.label" }), { key: "Enter" });
    await waitFor(() => expect(api.sendMessage).toHaveBeenCalledWith("with-an", expect.any(String), "Hi An", expect.anything()));
    expect(api.directConversation).toHaveBeenCalledWith("u-an");
    expect(await screen.findByRole("heading", { name: "An" })).toBeTruthy();
  });

  const row = { unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
  const page = () => render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
  const ready = () => {
    session.settings = {};
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
  };

  it("opens a hidden chat someone asks for and brings it back to the list (BUG-331)", async () => {
    window.history.replaceState(null, "", "/chat?c=old");
    ready();
    const [self, old] = [{ ...row, id: "self", type: 2, title: null }, { ...row, id: "old", type: 0, title: "Old friend" }];
    api.conversations.mockResolvedValue([self]);
    api.allConversations.mockResolvedValue([self, { ...old, hidden: true }]);
    onTestFinished(() => { api.allConversations.mockResolvedValue([]); });
    api.unhideConversation.mockImplementation(async () => { api.conversations.mockResolvedValue([old, self]); return old; });
    page();
    expect(await screen.findByRole("heading", { name: "Old friend" })).toBeTruthy();
    expect(api.unhideConversation).toHaveBeenCalledWith("old");
  });

  it("offers a first chat while there is only the chat with oneself, not once there is another (T-995)", async () => {
    window.history.replaceState(null, "", "/chat");
    ready();
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }]);
    page();
    const card = (await screen.findByText("firstUse.chat")).parentElement!;
    fireEvent.click(within(card).getByRole("button", { name: "people.newChat" }));
    expect(await screen.findByLabelText("people.to")).toBeTruthy();
    expect(screen.queryByText("firstUse.chat")).toBeNull();
    cleanup();
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "an", type: 0, title: "An" }]);
    page();
    await screen.findAllByText("An");
    expect(screen.queryByText("firstUse.chat")).toBeNull();
  });

  it("starts the group these people do not have, finds the one they have, and makes no second one when sending fails (T-993)", async () => {
    window.history.replaceState(null, "", "/chat");
    ready();
    const people = [{ userId: "u-an", displayName: "An", email: null }, { userId: "u-bo", displayName: "Bo", email: null }];
    api.people.mockImplementation(async (query: string) => people.filter((one) => one.displayName === query));
    const list = [{ ...row, id: "self", type: 2, title: null }, { ...row, id: "trio", type: 1, title: "Trio", lastMessageAt: "2026-12-02T00:00:00Z" }];
    api.conversations.mockResolvedValue(list);
    api.allConversations.mockResolvedValue(list);
    api.members.mockImplementation(async () => [{ userId: "me" }, { userId: "u-an" }, { userId: "u-cy" }].map((one) => ({ ...one, displayName: "x" })));
    onTestFinished(() => { api.members.mockReset().mockResolvedValue([]); api.people.mockReset().mockResolvedValue([]); api.allConversations.mockResolvedValue([]); });
    page();
    fireEvent.click(await screen.findByRole("button", { name: "people.newChat" }));
    for (const one of ["An", "Bo"]) {
      fireEvent.change(await screen.findByLabelText("people.to"), { target: { value: one } });
      fireEvent.click(within(await screen.findByRole("option", { name: new RegExp(one) })).getByRole("button"));
    }
    await waitFor(() => expect(api.members).toHaveBeenCalledWith("trio"));
    expect(screen.queryByText(/people.haveGroup/)).toBeNull(); // Trio is with someone else
    api.groupConversation.mockResolvedValue({ id: "new" });
    api.sendMessage.mockRejectedValueOnce(new Error("offline")).mockResolvedValue({ id: "m", conversationId: "new", sequence: 1, changeSequence: 1 });
    const box = () => screen.getByRole("textbox", { name: "composer.label" });
    fireEvent.change(box(), { target: { value: "Hello both" } });
    fireEvent.keyDown(box(), { key: "Enter" });
    await screen.findByText("composer.sendFailed");
    api.conversations.mockResolvedValue([...list, { ...row, id: "new", type: 1, title: "An, Bo" }]);
    fireEvent.keyDown(box(), { key: "Enter" });
    expect(await screen.findByRole("heading", { name: "An, Bo" })).toBeTruthy();
    expect(api.groupConversation.mock.calls).toEqual([["", ["u-an", "u-bo"]]]);
    expect(api.sendMessage).toHaveBeenLastCalledWith("new", expect.any(String), "Hello both", expect.anything());
  });

  it("names someone added by another person, and asks a left chat for no tabs (BUG-184, BUG-186)", async () => {
    window.history.replaceState(null, "", "/chat?c=ops");
    session.settings = {};
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 1, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "ops", type: 1, title: "Ops" }, { ...row, id: "old", type: 1, title: "Old", hasLeft: true }]);
    api.messages.mockResolvedValue({ messages: [{ id: "n1", conversationId: "ops", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: "n1", kind: 1, bodyHtml: "", bodyText: "", importance: 0,
      event: { type: "members.added", actorId: "ann", userIds: ["new"] }, reactions: [], sentAt: "2026-12-23T00:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] }],
      hasMore: false, lastSequence: 1, changeCursor: 1, newestSequence: 1 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 1 });
    api.members.mockClear();
    api.chatTabs.mockClear();
    onTestFinished(() => { api.members.mockResolvedValue([]); });
    render(<MemoryRouter initialEntries={["/chat?c=ops"]}><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Ops" });
    await waitFor(() => expect(api.members).toHaveBeenCalled());
    await waitFor(() => expect(api.chatTabs).toHaveBeenCalledWith("ops"));
    const before = api.members.mock.calls.length;
    live.forEach((handler) => handler({ id: "e1", type: "chat.message.created", payload: { conversationId: "ops", message: { sequence: 2, senderId: "ann", kind: 1 } } }));
    await waitFor(() => expect(api.members.mock.calls.length).toBeGreaterThan(before));
    fireEvent.click(screen.getByText("Old").closest("button")!);
    await screen.findByRole("heading", { name: "Old" });
    await waitFor(() => expect(api.members).toHaveBeenCalledWith("old"));
    expect(api.chatTabs).not.toHaveBeenCalledWith("old");
  });

  it("shows chats read-only and offers no new chat when the messaging policy turns chat off (T-634)", async () => {
    window.history.replaceState(null, "", "/chat?c=forum");
    session.settings = {};
    session.me = { userId: "me", chat: false };
    onTestFinished(() => { session.me = { userId: "me" }; });
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "forum", type: 1, title: "Forum" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    render(<MemoryRouter initialEntries={["/chat?c=forum"]}><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("chat.chatOff")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "people.newChat" })).toBeNull();
  });

  it("shows the newest message under each chat unless previews are turned off (T-359)", async () => {
    window.history.replaceState(null, "", "/chat");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null },
      { ...row, id: "ana", type: 0, title: "Ana", lastSenderId: "ana-id", lastSenderName: "Ana Vu", lastPreview: "See you at nine" },
      { ...row, id: "crew", type: 1, title: "Crew", lastSenderId: "bo-id", lastSenderName: "Bo Le", lastPreview: "Shipped" },
      { ...row, id: "zed", type: 0, title: "Zed", lastSenderId: "zed-id", lastSenderName: "Zed", lastPreview: "" },
      { ...row, id: "bot", type: 0, title: "Builds", lastSenderId: "bot-id", lastSenderName: "Builds", lastPreview: "", lastCard: true }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    const view = () => render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    view();
    // One-on-one: the text alone; a group names who wrote it.
    expect(await screen.findByText("See you at nine")).toBeTruthy();
    expect(await screen.findByText("chat.previewFrom")).toBeTruthy();
    expect(screen.getByText("chat.previewFile")).toBeTruthy();
    expect(screen.getByText("chat.previewCard")).toBeTruthy(); // an app's card with no text
    cleanup();
    session.settings = { chatListPreviews: false };
    view();
    expect(await screen.findByText("Crew")).toBeTruthy();
    expect(screen.queryByText("See you at nine")).toBeNull();
    cleanup();
    // Compact spacing hides them unless turned on (T-504); turned on, they show again.
    session.settings = { density: "compact" };
    view();
    expect(await screen.findByText("Crew")).toBeTruthy();
    expect(screen.queryByText("See you at nine")).toBeNull();
    cleanup();
    session.settings = { density: "compact", chatListPreviews: true };
    view();
    expect(await screen.findByText("See you at nine")).toBeTruthy();
    session.settings = {};
  });

  it("names a channel's team under it unless previews are off, as compact spacing has them by default (T-504)", () => {
    const team = { id: "t1", name: "Ops team", channels: [] } as unknown as Parameters<typeof ChannelEntry>[0]["team"];
    const channel = { id: "c1", name: "General" } as unknown as Parameters<typeof ChannelEntry>[0]["channel"];
    const entry = () => render(<MemoryRouter><ChannelEntry team={team} channel={channel} sections={[]} showTeam /></MemoryRouter>);
    entry();
    expect(screen.getByText("Ops team")).toBeTruthy();
    cleanup();
    session.settings = { density: "compact" };
    // A name several teams share keeps its team, previews or not.
    entry();
    expect(screen.getByText("Ops team")).toBeTruthy();
    cleanup();
    const filed = [{ id: "s1", name: "Mine", conversationIds: ["c1"] }] as unknown as Parameters<typeof ChannelEntry>[0]["sections"];
    render(<MemoryRouter><ChannelEntry team={team} channel={channel} sections={filed} /></MemoryRouter>);
    expect(screen.queryByText("Ops team")).toBeNull();
    session.settings = {};
  });

  it("turns previews on from the combined list, where they start off (T-505)", async () => {
    session.settings = { chatLayout: "combined" };
    api.saveSettings.mockImplementation((settings: unknown) => Promise.resolve(settings));
    const teams = [{ id: "t1", name: "Ops team", archived: false, channels: [{ id: "c1", name: "General" }] }] as unknown as Parameters<typeof TeamsAndChannels>[0]["teams"];
    render(<MemoryRouter><TeamsAndChannels teams={teams} /></MemoryRouter>);
    const button = screen.getByRole("button", { name: "chat.listPreviews" });
    expect(button.getAttribute("aria-pressed")).toBe("false");
    fireEvent.click(button);
    expect(api.saveSettings).toHaveBeenCalledWith({ chatLayout: "combined", chatListPreviews: true });
    await waitFor(() => expect(session.settings).toEqual({ chatLayout: "combined", chatListPreviews: true }));
    session.settings = {};
  });

  it("opens the chat a link names, even when the list loads after the page", async () => {
    window.history.replaceState(null, "", "/chat?c=ana");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 0, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null,
      markedUnread: false, imageVersion: null };
    let loaded: (rows: unknown[]) => void = () => undefined;
    api.conversations.mockReturnValue(new Promise((resolve) => { loaded = resolve; }));
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await waitFor(() => expect(api.conversations).toHaveBeenCalled());
    loaded([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "ana", title: "Ana" }]);
    expect(await screen.findByRole("heading", { name: "Ana" })).toBeTruthy();
    expect(window.location.search).toBe("");
  });

  it("a window opened to start a chat becomes that chat's window, named after it, ready to write (T-935, BUG-169)", async () => {
    window.history.replaceState(null, "", "/chat?new=1&popout=1");
    const title = document.title;
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 0, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null,
      markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "ana", title: "Ana" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    const people = vi.fn().mockResolvedValue([{ userId: "u-ana", displayName: "Ana", email: null, isGuest: false }]);
    Object.assign(api, { people, directConversation: vi.fn().mockResolvedValue({ id: "ana" }) });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    api.allConversations.mockResolvedValue([{ ...row, id: "ana", title: "Ana", directUserOneId: "me", directUserTwoId: "u-ana" }]);
    onTestFinished(() => { api.allConversations.mockResolvedValue([]); });
    const to = await screen.findByRole("textbox", { name: "people.to" });
    await waitFor(() => expect(api.messages).toHaveBeenCalled()); // the first chat is chosen behind "New chat"
    expect(window.location.search).toBe("?new=1&popout=1");
    expect(document.title).toBe(title);
    fireEvent.change(to, { target: { value: "ana" } });
    await screen.findByRole("option", { name: /Ana/ });
    fireEvent.keyDown(to, { key: "Enter" });
    await screen.findByText(/people.haveChat/); // they have a chat: it opens (T-993)
    fireEvent.keyDown(to, { key: "Enter" });
    expect(await screen.findByRole("heading", { name: "Ana" })).toBeTruthy();
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole("textbox", { name: "composer.label" })));
    expect(window.location.search).toBe("?c=ana&popout=1");
    expect(document.title).toBe("Ana");
    document.title = title;
    window.history.replaceState(null, "", "/chat");
  });

  it("stops saying someone is typing once their message is in, and catches up when the connection is back (BUG-178, BUG-179)", async () => {
    window.history.replaceState(null, "", "/chat?c=ana");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 0, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "ana", title: "Ana" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    const changes = vi.fn().mockResolvedValue({ messages: [{ id: "m1", conversationId: "ana", sequence: 1, changeSequence: 1, senderId: "u-ana", clientMessageId: "c", kind: 0,
      bodyHtml: "", bodyText: "Here it is", importance: 0, event: null, reactions: [], sentAt: "2026-12-23T00:00:00Z", editedAt: null, isDeleted: false, replyTo: null,
      forwarded: null, mentions: [], attachments: [] }], hasMore: false, changeCursor: 1 });
    Object.assign(api, { changes });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Ana" });
    await waitFor(() => expect(api.messages).toHaveBeenCalled());
    await screen.findByText("chat.startTitle");
    act(() => live.forEach((handler) => handler({ id: "e", type: "chat.typing", payload: { conversationId: "ana", userId: "u-ana" } })));
    expect(screen.getByText("chat.typingName")).toBeTruthy();
    // Several at once are told together (T-941); the one whose message is in leaves the line.
    act(() => live.forEach((handler) => handler({ id: "e2", type: "chat.typing", payload: { conversationId: "ana", userId: "u-bo" } })));
    expect(screen.getByText("chat.typingTwo")).toBeTruthy();
    act(() => live.forEach((handler) => handler({ id: "e3", type: "chat.typing", payload: { conversationId: "ana", userId: "u-cy" } })));
    expect(screen.getByText("chat.typingMany")).toBeTruthy();
    act(() => live.forEach((handler) => handler({ id: "e4", type: "chat.typing", payload: { conversationId: "other", userId: "u-di" } })));
    act(() => { window.dispatchEvent(new Event("bc:connected")); });
    expect((await screen.findAllByText("Here it is")).length).toBeGreaterThan(0);
    expect(screen.queryByText("chat.typingMany")).toBeNull();
    // The others stop counting a few seconds after their last key.
    await waitFor(() => expect(screen.queryByText(/chat\.typing/)).toBeNull(), { timeout: 8_000 });
  }, 60_000);

  it("offers no forwarding in a meeting chat whose organiser turned it off (T-148)", async () => {
    window.history.replaceState(null, "", "/chat?c=board");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 1, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    const conversations = (off: boolean) => [{ ...row, id: "self", type: 2, title: null }, { ...row, id: "board", type: 3, title: "Board", forwardingOff: off }];
    api.conversations.mockResolvedValue(conversations(true));
    api.messages.mockResolvedValue({ messages: [{ id: "m1", conversationId: "board", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: "c",
      kind: 0, bodyHtml: "numbers", bodyText: "numbers", importance: 0, event: null, reactions: [], sentAt: "2026-12-06T08:00:00Z", editedAt: null,
      isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] }], hasMore: false, lastSequence: 1, changeCursor: 1, newestSequence: 1 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 1 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { unmount } = render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("numbers")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "chat.forward" })).toBeNull();
    unmount();

    window.history.replaceState(null, "", "/chat?c=board");
    api.conversations.mockResolvedValue(conversations(false));
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByRole("button", { name: "chat.forward" })).toBeTruthy();
  });

  it("offers no edit, delete or urgent where the messaging policy does not allow them (BUG-133)", async () => {
    window.history.replaceState(null, "", "/chat?c=board");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 1, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "board", type: 1, title: "Board" }]);
    api.messages.mockResolvedValue({ messages: [{ id: "m1", conversationId: "board", sequence: 1, changeSequence: 1, senderId: "me", clientMessageId: "c",
      kind: 0, bodyHtml: "mine", bodyText: "mine", importance: 0, event: null, reactions: [], sentAt: "2026-12-06T08:00:00Z", editedAt: null,
      isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] }], hasMore: false, lastSequence: 1, changeCursor: 1, newestSequence: 1 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 1 });
    session.me = { userId: "me", editSentMessages: false, deleteSentMessages: false, urgentMessages: false };
    try {
      const { unmount } = render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
      expect(await screen.findByText("mine")).toBeTruthy();
      expect(screen.queryByRole("button", { name: "chat.edit" })).toBeNull();
      expect(screen.queryByRole("button", { name: "chat.delete" })).toBeNull();
      expect(screen.queryByRole("option", { name: "composer.urgent" })).toBeNull();
      unmount();

      session.me = { userId: "me" };
      window.history.replaceState(null, "", "/chat?c=board");
      render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
      expect(await screen.findByRole("button", { name: "chat.edit" })).toBeTruthy();
      expect(screen.getByRole("button", { name: "chat.delete" })).toBeTruthy();
      expect(screen.getByRole("option", { name: "composer.urgent" })).toBeTruthy();
      expect(screen.getByRole("button", { name: "call.audio" })).toBeTruthy();
    } finally {
      session.me = { userId: "me" };
    }
  });

  it("offers no call where the calling policy turns calling off (BUG-134)", async () => {
    window.history.replaceState(null, "", "/chat?c=board");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { unreadCount: 0, lastReadSequence: 1, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null };
    api.conversations.mockResolvedValue([{ ...row, id: "self", type: 2, title: null }, { ...row, id: "board", type: 1, title: "Board" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    session.me = { userId: "me", privateCalling: false };
    try {
      render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
      expect(await screen.findByRole("heading", { name: "Board" })).toBeTruthy();
      expect(screen.queryByRole("button", { name: "call.audio" })).toBeNull();
      expect(screen.queryByRole("button", { name: "call.video" })).toBeNull();
    } finally {
      session.me = { userId: "me" };
    }
  });

  it("labels a chat that has a saved draft", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 3, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null }]);
    api.drafts.mockResolvedValue([{ conversationId: "self", text: "half written", replyToMessageId: null, importance: 0, updatedAt: "", html: null }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("chat.draftLabel")).toBeTruthy();
    expect(screen.queryByText("chat.unread")).toBeNull();
  });

  it("shows 99+ when the server's unread count reached its cap", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 100, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null }]);
    api.drafts.mockResolvedValue([]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);
    expect(await screen.findByText("chat.unreadMany")).toBeTruthy();
  });
});

describe("reading the open chat", () => {
  afterEach(cleanup);

  it("clears its unread count in place once read to the newest message", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 3, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null, lastMessageAt: null }]);
    api.drafts.mockResolvedValue([]);
    const sent = (sequence: number) => ({ id: `m${sequence}`, conversationId: "self", sequence, changeSequence: sequence, senderId: "other",
      clientMessageId: `c${sequence}`, kind: 0, bodyHtml: "hi", bodyText: "hi", importance: 0, event: null, reactions: [],
      sentAt: "2026-11-29T00:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] });
    api.messages.mockResolvedValue({ messages: [sent(1), sent(2), sent(3)], hasMore: false, lastSequence: 3, changeCursor: 3, newestSequence: 3 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 3 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);

    await waitFor(() => expect(api.markConversationRead).toHaveBeenCalledWith("self", 3));
    await waitFor(() => expect(queryClient.getQueryData<{ unreadCount: number }[]>(["chats"])![0]!.unreadCount).toBe(0));
    expect(api.conversations).toHaveBeenCalledTimes(1);
  });

  it("reads the list once for the notices that come together, and leaves the open chat's tabs alone (BUG-357)", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockReset().mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 0, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null, lastMessageAt: null }]);
    api.drafts.mockResolvedValue([]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByText("chat.startTitle");
    queryClient.setQueryData(["chats", "self", "tabs"], []);
    act(() => { for (let i = 0; i < 5; i++) live.forEach((handler) => handler({ id: `l${i}`, type: "chat.list.changed", payload: { conversationId: "self" } })); });
    await waitFor(() => expect(api.conversations).toHaveBeenCalledTimes(2));
    await new Promise((done) => setTimeout(done, 400));
    expect(api.conversations).toHaveBeenCalledTimes(2);
    expect(queryClient.getQueryState(["chats", "self", "tabs"])?.isInvalidated).toBe(false);
  });

  it("keeps offering the first unread message after opening the chat has read it (BUG-104)", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 60, lastReadSequence: 0, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null, lastMessageAt: null }]);
    const sent = (sequence: number) => ({ id: `m${sequence}`, conversationId: "self", sequence, changeSequence: sequence, senderId: "other",
      clientMessageId: `c${sequence}`, kind: 0, bodyHtml: `m${sequence}`, bodyText: `m${sequence}`, importance: 0, event: null, reactions: [],
      sentAt: "2026-11-29T00:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] });
    api.messages.mockResolvedValue({ messages: Array.from({ length: 50 }, (_, i) => sent(i + 11)), hasMore: true, lastSequence: 60, changeCursor: 60, newestSequence: 60 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 60 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(<MemoryRouter><QueryClientProvider client={queryClient}><ChatPage /></QueryClientProvider></MemoryRouter>);

    await waitFor(() => expect(queryClient.getQueryData<{ unreadCount: number }[]>(["chats"])![0]!.unreadCount).toBe(0));
    expect(screen.getByRole("button", { name: "chat.jumpUnread" })).toBeTruthy();
  });

  it("brings each chat back with the tab it was left on (T-313)", async () => {
    window.history.replaceState(null, "", "/chat?c=ana");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 1, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null,
      markedUnread: false, imageVersion: null, lastMessageAt: null };
    api.conversations.mockResolvedValue([{ ...row, id: "ana", title: "Ana" }, { ...row, id: "bo", title: "Bo" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Ana" });
    fireEvent.click(screen.getByRole("tab", { name: "chat.tab.files" }));
    expect(screen.getByRole("tab", { name: "chat.tab.files" }).getAttribute("aria-selected")).toBe("true");

    fireEvent.click(screen.getAllByRole("button", { name: /^Bo/ })[0]!);
    await screen.findByRole("heading", { name: "Bo" });
    expect(screen.getByRole("tab", { name: "chat.tab.chat" }).getAttribute("aria-selected")).toBe("true");
    fireEvent.click((await screen.findAllByRole("button", { name: /^Ana/ }))[0]!);
    await screen.findByRole("heading", { name: "Ana" });
    expect(screen.getByRole("tab", { name: "chat.tab.files" }).getAttribute("aria-selected")).toBe("true");

    // Kept on the device: after a reload, Ana still opens on Files once left and come back to.
    fireEvent.click(screen.getAllByRole("button", { name: /^Bo/ })[0]!);
    await screen.findByRole("heading", { name: "Bo" });
    cleanup();
    window.history.replaceState(null, "", "/chat?c=bo");
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Bo" });
    fireEvent.click((await screen.findAllByRole("button", { name: /^Ana/ }))[0]!);
    await screen.findByRole("heading", { name: "Ana" });
    expect(screen.getByRole("tab", { name: "chat.tab.files" }).getAttribute("aria-selected")).toBe("true");
    localStorage.removeItem("bc.chatLeftAs");
  });

  it("keeps the list of chats while the open chat's messages load (BUG-153)", async () => {
    window.history.replaceState(null, "", "/chat?c=ana");
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 1, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null,
      markedUnread: false, imageVersion: null, lastMessageAt: null };
    api.conversations.mockResolvedValue([{ ...row, id: "ana", title: "Ana" }, { ...row, id: "bo", title: "Bo" }]);
    api.messages.mockReturnValue(new Promise(() => undefined));
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Ana" });
    expect((await screen.findAllByRole("button", { name: /^Bo/ })).length).toBeGreaterThan(0);
    expect(screen.getByText("app.loading")).toBeTruthy();
    expect(screen.queryByText("chat.startTitle")).toBeNull();
  });

  it("brings a chat back with its details pane open (T-910)", async () => {
    window.history.replaceState(null, "", "/chat?c=bo");
    localStorage.setItem("bc.chatLeftAs", JSON.stringify([["ana", { tab: "chat", members: false, details: true }], ["old", { tab: "chat", members: false }]]));
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    const row = { type: 1, unreadCount: 0, lastReadSequence: 0, hasLeft: false, pinnedOrder: null, hidden: false, mutedUntil: null,
      markedUnread: false, imageVersion: null, lastMessageAt: null };
    api.conversations.mockResolvedValue([{ ...row, id: "ana", title: "Ana" }, { ...row, id: "bo", title: "Bo" }]);
    api.messages.mockResolvedValue({ messages: [], hasMore: false, lastSequence: 0, changeCursor: 0, newestSequence: 0 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 0 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await screen.findByRole("heading", { name: "Bo" });
    expect(screen.queryByRole("complementary", { name: "chat.details.title" })).toBeNull();
    fireEvent.click((await screen.findAllByRole("button", { name: /^Ana/ }))[0]!);
    expect(await screen.findByRole("complementary", { name: "chat.details.title" })).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: /^Bo/ })[0]!);
    await screen.findByRole("heading", { name: "Bo" });
    expect(screen.queryByRole("complementary", { name: "chat.details.title" })).toBeNull();
    localStorage.removeItem("bc.chatLeftAs");
  });

  it("reads the open chat again when it is chosen after being marked unread (BUG-098)", async () => {
    api.selfConversation.mockResolvedValue({ id: "self", title: null });
    api.conversations.mockResolvedValue([{ id: "self", type: 2, title: null, unreadCount: 0, lastReadSequence: 1, hasLeft: false,
      pinnedOrder: null, hidden: false, mutedUntil: null, markedUnread: false, imageVersion: null, lastMessageAt: null }]);
    api.messages.mockResolvedValue({ messages: [{ id: "m1", conversationId: "self", sequence: 1, changeSequence: 1, senderId: "me", clientMessageId: "c1",
      kind: 0, bodyHtml: "hi", bodyText: "hi", importance: 0, event: null, reactions: [], sentAt: "2026-11-29T00:00:00Z", editedAt: null,
      isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] }], hasMore: false, lastSequence: 1, changeCursor: 1, newestSequence: 1 });
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 1 });
    render(<MemoryRouter><QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><ChatPage /></QueryClientProvider></MemoryRouter>);
    await waitFor(() => expect(api.markConversationRead).toHaveBeenCalledTimes(1));

    fireEvent.click(screen.getAllByRole("button", { name: /chat\.self/ })[0]!);
    await waitFor(() => expect(api.markConversationRead).toHaveBeenCalledTimes(2));
  });
});

describe("new messages in the cached chat list", () => {
  const chat = (id: string, lastMessageAt: string | null, pinnedOrder: number | null = null, unreadCount = 0) => ({
    id, type: 1, title: id, unreadCount, lastReadSequence: 0, hasLeft: false, pinnedOrder, hidden: false, mutedUntil: null,
    markedUnread: false, imageVersion: null, lastMessageAt,
  });
  const event = (conversationId: string, senderId: string, sentAt: string, kind = 0) => ({ conversationId, message: { conversationId, senderId, sentAt, kind } });

  it("moves the chat up, counts the message as unread and keeps pins first", () => {
    const client = new QueryClient();
    client.setQueryData(["chats"], [chat("p", "2026-11-29T01:00:00Z", 0), chat("a", "2026-11-29T05:00:00.5Z"), chat("b", "2026-11-29T04:00:00Z")]);
    expect(applyNewMessage(client, event("b", "other", "2026-11-29T06:00:00.45Z"), "me")).toBe(true);
    const list = client.getQueryData<{ id: string; unreadCount: number }[]>(["chats"])!;
    expect(list.map((item) => item.id)).toEqual(["p", "b", "a"]);
    expect(list.find((item) => item.id === "b")!.unreadCount).toBe(1);

    applyNewMessage(client, event("a", "me", "2026-11-29T07:00:00Z"), "me");
    expect(client.getQueryData<{ id: string; unreadCount: number }[]>(["chats"])!.find((item) => item.id === "a")!.unreadCount).toBe(0);
  });

  it("follows an edit of the newest message and reloads after it is deleted; older messages change nothing (T-359)", () => {
    const client = new QueryClient();
    client.setQueryData(["chats"], [{ ...chat("a", "2026-11-29T06:00:00Z"), lastPreview: "typo" }]);
    const changed = (sentAt: string, over: object) => ({ conversationId: "a", message: { conversationId: "a", sentAt, kind: 0, isDeleted: false, preview: "fixed", ...over } });
    expect(applyChangedNewest(client, changed("2026-11-29T05:00:00Z", {}))).toBe("none");
    expect(applyChangedNewest(client, changed("2026-11-29T06:00:00.000Z", {}))).toBe("applied");
    expect(client.getQueryData<{ lastPreview: string }[]>(["chats"])![0]!.lastPreview).toBe("fixed");
    expect(applyChangedNewest(client, changed("2026-11-29T06:00:00Z", { isDeleted: true, preview: null }))).toBe("reload");
  });

  it("takes the list's preview of the newest message from the notice (T-359)", () => {
    const client = new QueryClient();
    client.setQueryData(["chats"], [{ ...chat("a", null), lastSenderId: "x", lastSenderName: "Xu", lastPreview: "old" }]);
    const notice = { conversationId: "a", message: { conversationId: "a", senderId: "bo", sentAt: "2026-11-29T06:00:00Z", kind: 0, preview: "new words", senderName: "Bo Le" } };
    expect(applyNewMessage(client, notice, "me")).toBe(true);
    expect(client.getQueryData<{ lastSenderId: string; lastSenderName: string; lastPreview: string }[]>(["chats"])![0])
      .toMatchObject({ lastSenderId: "bo", lastSenderName: "Bo Le", lastPreview: "new words" });
  });

  it("asks for a reload for system messages, unknown chats and before the list exists", () => {
    const client = new QueryClient();
    expect(applyNewMessage(client, event("a", "other", "2026-11-29T06:00:00Z"), "me")).toBe(false);
    client.setQueryData(["chats"], [chat("a", null)]);
    expect(applyNewMessage(client, event("a", "other", "2026-11-29T06:00:00Z", 1), "me")).toBe(false);
    expect(applyNewMessage(client, event("new", "other", "2026-11-29T06:00:00Z"), "me")).toBe(false);
    expect(applyNewMessage(client, { conversationId: "a" }, "me")).toBe(false);
  });

  it("reloads instead of editing in place while the list is being fetched", async () => {
    const client = new QueryClient();
    client.setQueryData(["chats"], [chat("a", null)]);
    let finish: (value: unknown) => void = () => undefined;
    void client.fetchQuery({ queryKey: ["chats"], queryFn: () => new Promise((resolve) => { finish = resolve; }), staleTime: 0 });
    expect(applyNewMessage(client, event("a", "other", "2026-11-29T06:00:00Z"), "me")).toBe(false);
    finish([chat("a", null)]);
  });
});

describe("forwarded copies", () => {
  it("name the writer by the name kept with the copy, even when this chat does not know them (BUG-102)", () => {
    const view = toMessageView({ id: "m", conversationId: "c", sequence: 1, changeSequence: 1, senderId: "me", clientMessageId: "x", kind: 0,
      bodyHtml: "see", bodyText: "see", importance: 0, event: null, reactions: [], sentAt: "2026-12-07T00:00:00Z", editedAt: null,
      isDeleted: false, replyTo: null, mentions: [], attachments: [],
      forwarded: [{ conversationId: "o", messageId: "s", senderId: "stranger", sentAt: "2026-12-07T00:00:00Z", bodyHtml: "hi", bodyText: "hi", senderName: "Ana Wang" }] } as never,
      "me", ((key: string) => key) as never);
    expect(view.forwarded?.[0]?.author).toBe("Ana Wang");
  });
});
