import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
const messages = vi.fn();
const sendMessage = vi.fn((_chat: string, _id: string, _text: string) => Promise.resolve({}));
vi.mock("../api/client", () => ({
  api: {
    messages: (chat: string, page: object) => messages(chat, page),
    members: () => Promise.resolve([{ userId: "an", displayName: "An" }, { userId: "me", displayName: "Me" }]),
    sendMessage: (chat: string, id: string, text: string) => sendMessage(chat, id, text),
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
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: { options: (id: string) => options(id) },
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
});
