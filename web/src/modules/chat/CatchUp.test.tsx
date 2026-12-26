import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { messages: vi.fn(), markConversationRead: vi.fn(), listAction: vi.fn(), sendMessage: vi.fn(),
  followedPosts: vi.fn(() => Promise.resolve([] as unknown[])), activity: vi.fn(() => Promise.resolve([] as unknown[])), activityRead: vi.fn(), markFollowedPost: vi.fn() };
vi.mock("../../api/client", () => ({ api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CatchUp, catchUpDeck } = await import("./CatchUp");
const chat = (id: string, more: object) => ({ id, type: 1, title: id, lastReadSequence: 1, unreadCount: 1, lastMessageAt: "2026-12-14T08:00:00Z", hasLeft: false,
  hidden: false, mutedUntil: null, markedUnread: false, mentionedUnread: false, ...more }) as never;
const chats = [
  chat("Design", { lastMessageAt: "2026-12-14T09:00:00Z" }),
  chat("Budget", { mentionedUnread: true }),
  chat("Muted group", { mutedUntil: "9999-12-31T00:00:00Z" }),
  chat("Muted but names me", { mutedUntil: "9999-12-31T00:00:00Z", mentionedUnread: true, lastMessageAt: "2026-12-14T07:00:00Z" }),
  chat("Read", { unreadCount: 0 }),
];

describe("Catch up (T-516)", () => {
  it("holds the chats needing me, mentions first or most recent first", () => {
    expect(catchUpDeck(chats, "mentions").map((c: { id: string }) => c.id)).toEqual(["Budget", "Muted but names me", "Design"]);
    expect(catchUpDeck(chats, "recent").map((c: { id: string }) => c.id)).toEqual(["Design", "Budget", "Muted but names me"]);
  });

  it("marks a card read, keeps one unread, undoes, replies, and ends caught up", async () => {
    api.messages.mockImplementation((id: string) => Promise.resolve({ messages: [
      { id: `${id}-1`, sequence: 2, senderId: "ann", bodyText: `News in ${id}`, isDeleted: false, event: null },
    ], newestSequence: 2 }));
    api.markConversationRead.mockResolvedValue({ lastReadSequence: 2 });
    api.listAction.mockResolvedValue({});
    api.sendMessage.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}>
      <CatchUp conversations={chats} titleOf={(id) => id} nameOf={() => "Ann"} onOpen={() => undefined} onOpenPost={() => undefined} onClose={() => undefined} />
    </QueryClientProvider>);
    expect(await screen.findByText("News in Budget")).toBeTruthy();
    expect(screen.getByText("3 to go")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Mark as read" }));
    expect(api.markConversationRead).toHaveBeenCalledWith("Budget", 2);
    expect(await screen.findByText("News in Muted but names me")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Undo" }));
    await waitFor(() => expect(api.listAction).toHaveBeenCalledWith("Budget", "markUnread"));
    expect(await screen.findByText("News in Budget")).toBeTruthy();
    // Swiping left keeps it unread; nothing is marked.
    const card = screen.getByRole("article", { name: "Budget" });
    fireEvent.pointerDown(card, { clientX: 300 });
    fireEvent.pointerUp(card, { clientX: 100 });
    expect(await screen.findByText("News in Muted but names me")).toBeTruthy();
    expect(api.markConversationRead).toHaveBeenCalledTimes(1);

    fireEvent.change(screen.getByLabelText("Reply"), { target: { value: "On it" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(api.sendMessage).toHaveBeenCalledWith("Muted but names me", expect.any(String), "On it"));
    expect(await screen.findByText("News in Design")).toBeTruthy();
    fireEvent.keyDown(screen.getByRole("article", { name: "Design" }), { key: "ArrowRight" });
    expect(await screen.findByText("You're all caught up.")).toBeTruthy();
  });

  it("keeps the card and the reply when it could not be sent (BUG-175)", async () => {
    api.messages.mockResolvedValue({ messages: [], newestSequence: 2 });
    api.sendMessage.mockRejectedValueOnce(new Error("offline"));
    render(<QueryClientProvider client={new QueryClient()}>
      <CatchUp conversations={chats} titleOf={(id) => id} nameOf={() => "Ann"} onOpen={() => undefined} onOpenPost={() => undefined} onClose={() => undefined} />
    </QueryClientProvider>);
    const box = await screen.findByRole("textbox", { name: "Reply" }) as HTMLInputElement;
    const card = screen.getByRole("article").getAttribute("aria-label");
    fireEvent.change(box, { target: { value: "On it" } });
    fireEvent.keyDown(box, { key: "ArrowLeft" }); // moves the cursor in the reply, not to the next card
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(box.value).toBe("On it");
    expect(screen.getByRole("article").getAttribute("aria-label")).toBe(card);
  });

  it("goes through followed threads with new replies too, reading or unreading their replies (T-521)", async () => {
    const post = { teamId: "t1", teamName: "Launch", channelId: "ch1", channelName: "General", postId: "p1", subject: "Release plan", text: "Plan",
      authorId: "ann", lastActivityAt: "2026-12-14T10:00:00Z", unread: 2 };
    api.followedPosts.mockResolvedValue([post, { ...post, postId: "p2", subject: "Old", unread: 0 }]);
    api.activity.mockResolvedValue([
      { id: "a1", kind: 10, conversationId: "p1", actorName: "Bao", preview: "Shipping Friday", read: false },
      { id: "a2", kind: 5, conversationId: "p1", actorName: "Chi", preview: "Agreed", read: false },
      { id: "a3", kind: 10, conversationId: "p1", actorName: "Dan", preview: "Seen already", read: true },
    ]);
    api.activityRead.mockResolvedValue({});
    const opened = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <CatchUp conversations={[]} titleOf={(id) => id} nameOf={() => "Ann"} onOpen={() => undefined} onOpenPost={opened} onClose={() => undefined} />
    </QueryClientProvider>);
    const card = await screen.findByRole("article", { name: "Release plan" });
    expect(card.textContent).toContain("Followed thread in General · Launch");
    expect(await screen.findByText("Shipping Friday")).toBeTruthy();
    expect(screen.queryByText("Seen already")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Go to post" }));
    expect(opened).toHaveBeenCalledWith(post);
    fireEvent.click(screen.getByRole("button", { name: "Mark as read" }));
    await waitFor(() => expect(api.activityRead).toHaveBeenCalledTimes(2));
    expect(api.activityRead).toHaveBeenCalledWith("a1", true);
    expect(await screen.findByText("You're all caught up.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Undo" }));
    await waitFor(() => expect(api.activityRead).toHaveBeenCalledWith("a2", false));
  });

  it("marks the post itself when it is followed through its channel, which has no activity entries (T-981)", async () => {
    api.followedPosts.mockResolvedValue([{ teamId: "t1", teamName: "Launch", channelId: "ch1", channelName: "General", postId: "p1", subject: "Release plan", text: "Plan",
      authorId: "ann", lastActivityAt: "2026-12-14T10:00:00Z", unread: 2, byChannel: true }]);
    api.activity.mockResolvedValue([]);
    api.activityRead.mockClear();
    api.markFollowedPost.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}>
      <CatchUp conversations={[]} titleOf={(id) => id} nameOf={() => "Ann"} onOpen={() => undefined} onOpenPost={() => undefined} onClose={() => undefined} />
    </QueryClientProvider>);
    expect((await screen.findByRole("article", { name: "Release plan" })).textContent).toContain("2");
    fireEvent.click(screen.getByRole("button", { name: "Mark as read" }));
    await waitFor(() => expect(api.markFollowedPost).toHaveBeenCalledWith("p1", true));
    fireEvent.click(screen.getByRole("button", { name: "Undo" }));
    await waitFor(() => expect(api.markFollowedPost).toHaveBeenLastCalledWith("p1", false));
    expect(api.activityRead).not.toHaveBeenCalled();
  });

  it("shows a dot when more arrives after everything was caught up, and deals it (T-522)", async () => {
    api.followedPosts.mockResolvedValue([]);
    api.activity.mockResolvedValue([]);
    api.messages.mockImplementation((id: string) => Promise.resolve({ messages: [
      { id: `${id}-1`, sequence: 2, senderId: "ann", bodyText: `News in ${id}`, isDeleted: false, event: null }], newestSequence: 2 }));
    api.markConversationRead.mockResolvedValue({});
    const one = [chat("Design", {})];
    const view = (list: never[]) => <QueryClientProvider client={client}>
      <CatchUp conversations={list} titleOf={(id) => id} nameOf={() => "Ann"} onOpen={() => undefined} onOpenPost={() => undefined} onClose={() => undefined} />
    </QueryClientProvider>;
    const client = new QueryClient();
    const { rerender } = render(view(one));
    fireEvent.click(await screen.findByRole("button", { name: "Mark as read" }));
    expect(await screen.findByText("You're all caught up.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /more to catch up/ })).toBeNull();
    rerender(view([chat("Design", { unreadCount: 0 }), chat("Budget", { lastMessageAt: "2026-12-14T11:00:00Z" })]));
    fireEvent.click(screen.getByRole("button", { name: "1 more to catch up" }));
    expect(await screen.findByText("News in Budget")).toBeTruthy();
  });
});
