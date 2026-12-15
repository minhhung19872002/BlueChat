import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
const messages = vi.fn();
const sendMessage = vi.fn((_chat: string, _id: string, _text: string) => Promise.resolve({}));
const channelPost = vi.fn();
const directConversation = vi.fn((_userId: string) => Promise.resolve({ id: "dm1", title: "An" }));
const groupConversation = vi.fn((_title: string, _ids: string[]) => Promise.resolve({ id: "g1", title: "An, Bo" }));
const replyToPost = vi.fn((_team: string, _channel: string, _post: string, _id: string, _text: string) => Promise.resolve({}));
vi.mock("../api/client", () => ({
  api: {
    messages: (chat: string, page: object) => messages(chat, page),
    members: () => Promise.resolve([{ userId: "an", displayName: "An" }, { userId: "me", displayName: "Me" }]),
    sendMessage: (chat: string, id: string, text: string) => sendMessage(chat, id, text),
    channelPost: (team: string, channel: string, post: string) => channelPost(team, channel, post),
    teamMembers: () => Promise.resolve([{ userId: "bo", displayName: "Bo" }]),
    replyToPost: (team: string, channel: string, post: string, id: string, text: string) => replyToPost(team, channel, post, id, text),
    directConversation: (userId: string) => directConversation(userId),
    groupConversation: (title: string, ids: string[]) => groupConversation(title, ids),
  },
}));
const createInChat = vi.fn((_chat: string, _poll: object) => Promise.resolve({}));
vi.mock("../api/polls", async (original) => ({
  ...(await original<typeof import("../api/polls")>()),
  pollsApi: {
    createInChat: (chat: string, poll: object) => createInChat(chat, poll),
    results: () => Promise.resolve({ pollId: "p1", closed: false, myChoices: [], voters: 0, counts: [0, 0], names: null }),
    vote: vi.fn(), close: vi.fn(),
  },
}));
const options = vi.fn();
const getMeeting = vi.fn((_id: string) => Promise.resolve<{ teamId: string | null; channelId: string | null }>({ teamId: null, channelId: null }));
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: { options: (id: string) => options(id), get: (id: string) => getMeeting(id) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });

const { CallChat } = await import("./CallChat");

const message = (sequence: number, senderId: string, bodyText: string, event: object | null = null) => ({
  id: `m${sequence}`, conversationId: "chat1", sequence, changeSequence: sequence, senderId, clientMessageId: "", kind: 0,
  bodyHtml: bodyText, bodyText, importance: 0, event, reactions: [], sentAt: "", editedAt: null, isDeleted: false,
  replyTo: null, forwarded: null, mentions: [], attachments: [],
});

describe("chat in a call", () => {
  it("shows the call's chat, takes new messages of that chat only, and sends", async () => {
    messages.mockResolvedValueOnce({ messages: [message(1, "an", "Hello"), message(2, "an", "", { type: "call.started" })], hasMore: false });
    render(<CallChat conversationId="chat1" onClose={() => undefined} />);
    expect(await screen.findByText("Hello")).toBeTruthy();
    expect(await screen.findByText("An")).toBeTruthy();
    expect(screen.queryAllByRole("listitem")).toHaveLength(1);

    messages.mockResolvedValueOnce({ messages: [message(3, "me", "Can you hear me?")], hasMore: false });
    act(() => handlers.forEach((h) => h({ type: "chat.message.created", payload: { conversationId: "other" } })));
    act(() => handlers.forEach((h) => h({ type: "chat.message.created", payload: { conversationId: "chat1" } })));
    expect(await screen.findByText("Can you hear me?")).toBeTruthy();
    expect(messages).toHaveBeenCalledTimes(2);
    expect(messages).toHaveBeenLastCalledWith("chat1", { after: 2, limit: 30 });

    fireEvent.change(screen.getByRole("textbox", { name: "Write a message" }), { target: { value: " Yes " } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(sendMessage).toHaveBeenCalledWith("chat1", expect.any(String), "Yes"));
  });

  it("shows polls of the meeting's chat and lets those who run the meeting start one", async () => {
    const poll = { id: "p1", question: "Lunch?", options: [{ id: 0, text: "Pho" }, { id: 1, text: "Bun" }], multipleSelections: false,
      recordNames: false, shareResults: true, closed: false, createdBy: "an" };
    messages.mockResolvedValueOnce({ messages: [{ ...message(1, "an", "Lunch?"), poll }], hasMore: false });
    const { rerender } = render(<CallChat conversationId="chat1" canPoll onClose={() => undefined} />);
    expect(await screen.findByText("Pho")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "New poll" }));
    fireEvent.change(await screen.findByLabelText("Question"), { target: { value: "Next meeting?" } });
    const answers = screen.getAllByRole("textbox").filter((box) => box.getAttribute("aria-label")?.startsWith("Option"));
    fireEvent.change(answers[0]!, { target: { value: "Monday" } });
    fireEvent.change(answers[1]!, { target: { value: "Friday" } });
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Send" }));
    await waitFor(() => expect(createInChat).toHaveBeenCalledWith("chat1", expect.objectContaining({ question: "Next meeting?", options: ["Monday", "Friday"] })));

    rerender(<CallChat conversationId="chat1" onClose={() => undefined} />);
    expect(screen.queryByRole("button", { name: "New poll" })).toBeNull();
  });

  it("locks the box while the organiser has the meeting chat off, and opens it when they turn it on (BUG-114: the event carries the call)", async () => {
    messages.mockResolvedValue({ messages: [] });
    options.mockResolvedValueOnce({ chat: "Off" }).mockResolvedValueOnce({ chat: "On" });
    render(<CallChat conversationId="c1" meetingId="m1" onClose={() => undefined} />);
    expect(await screen.findByText("The organizer turned the meeting chat off.")).toBeTruthy();
    expect(screen.queryByLabelText("Write a message")).toBeNull();
    act(() => { for (const handler of handlers) handler({ type: "call.changed", payload: { call: { conversationId: "c1" }, callerName: "Ana" } }); });
    await waitFor(() => expect(screen.queryByText("The organizer turned the meeting chat off.")).toBeNull());
  });

  it("reads and writes a channel meeting's chat through its channel: the post's thread (BUG-120)", async () => {
    options.mockResolvedValue({ chat: "On" });
    let meetingRead: (m: { teamId: string; channelId: string }) => void = () => undefined;
    getMeeting.mockReturnValueOnce(new Promise((resolve) => { meetingRead = resolve; }));
    channelPost.mockResolvedValueOnce({ postId: "post1", post: message(1, "bo", "Daily sync"), replies: [message(2, "bo", "Morning")] })
      .mockResolvedValueOnce({ postId: "post1", post: message(1, "bo", "Daily sync"), replies: [message(2, "bo", "Morning"), message(3, "bo", "Ready")] });
    render(<CallChat conversationId="post1" meetingId="m1" canPoll onClose={() => undefined} />);
    // Nothing goes out before it is known where: the chat API refuses a channel thread.
    fireEvent.change(await screen.findByRole("textbox", { name: "Write a message" }), { target: { value: "Early" } });
    expect((screen.getByRole("button", { name: "Send" }) as HTMLButtonElement).disabled).toBe(true);
    await act(async () => { meetingRead({ teamId: "t1", channelId: "ch1" }); await Promise.resolve(); });
    expect(await screen.findByText("Morning")).toBeTruthy();
    expect(screen.getAllByText("Bo").length).toBeGreaterThan(0);
    expect(messages).not.toHaveBeenCalled();
    expect(screen.queryByRole("button", { name: "New poll" })).toBeNull();
    act(() => handlers.forEach((h) => h({ type: "channel.activity", payload: { teamId: "t1", channelId: "ch1", postId: "post1" } })));
    expect(await screen.findByText("Ready")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(replyToPost).toHaveBeenCalledWith("t1", "ch1", "post1", expect.any(String), "Early"));
    expect(sendMessage).not.toHaveBeenCalled();
  });

  it("opens side chats beside the meeting chat: one person their one-on-one chat, several a group chat (T-048)", async () => {
    messages.mockResolvedValue({ messages: [message(1, "an", "meeting hello")], hasOlder: false, hasNewer: false });
    render(<CallChat conversationId="chat1" onClose={() => undefined} people={[{ userId: "an", displayName: "An" }, { userId: "bo", displayName: "Bo" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "Side chat" }));
    fireEvent.click(screen.getByLabelText("An"));
    fireEvent.click(screen.getByRole("button", { name: "Start chat" }));
    await waitFor(() => expect(directConversation).toHaveBeenCalledWith("an"));
    const tabs = await screen.findByRole("tablist");
    expect(within(tabs).getByRole("tab", { name: "An" }).getAttribute("aria-selected")).toBe("true");
    await waitFor(() => expect(messages).toHaveBeenCalledWith("dm1", expect.anything()));
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "just us" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(sendMessage).toHaveBeenCalledWith("dm1", expect.any(String), "just us"));

    fireEvent.click(screen.getByRole("button", { name: "Side chat" }));
    fireEvent.click(screen.getByLabelText("An"));
    fireEvent.click(screen.getByLabelText("Bo"));
    fireEvent.click(screen.getByRole("button", { name: "Start chat" }));
    await waitFor(() => expect(groupConversation).toHaveBeenCalledWith("An, Bo", ["an", "bo"]));
    fireEvent.click(await within(tabs).findByRole("tab", { name: "Meeting chat" }));
    expect(await screen.findByText("meeting hello")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Close the side chat with An" }));
    expect(within(screen.getByRole("tablist")).queryByRole("tab", { name: "An" })).toBeNull();

    // Closing the chat panel and opening it again keeps the side chats still open.
    cleanup();
    render(<CallChat conversationId="chat1" onClose={() => undefined} people={[{ userId: "an", displayName: "An" }, { userId: "bo", displayName: "Bo" }]} />);
    const kept = within(screen.getByRole("tablist")).getAllByRole("tab");
    expect(kept.map((tab) => tab.textContent)).toEqual(["Meeting chat", "An, Bo"]);
    expect(kept[0]!.getAttribute("aria-selected")).toBe("true");
  });

  it("offers no side chats when the person turned them off", () => {
    messages.mockResolvedValue({ messages: [], hasOlder: false, hasNewer: false });
    render(<CallChat conversationId="chat1" onClose={() => undefined} people={[{ userId: "an", displayName: "An" }]} sideChats={false} />);
    expect(screen.queryByRole("button", { name: "Side chat" })).toBeNull();
  });
});
