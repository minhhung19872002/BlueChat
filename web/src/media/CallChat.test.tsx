import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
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
});
