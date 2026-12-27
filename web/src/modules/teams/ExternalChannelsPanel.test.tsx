import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const external = { list: vi.fn(), members: vi.fn(), posts: vi.fn(), post: vi.fn(), reply: vi.fn(), addMember: vi.fn(), edit: vi.fn(), remove: vi.fn(), react: vi.fn(),
  unread: vi.fn(async () => [] as unknown[]), markRead: vi.fn(), upload: vi.fn(), open: vi.fn(),
  joinMeeting: vi.fn(), ticket: vi.fn(), reportQuality: vi.fn() };
vi.mock("../../api/externalChannels", () => ({ externalChannelsApi: external }));
let handler: ((event: { type: string; payload: unknown }) => void) | null = null;
const entered = vi.fn();
vi.mock("./ExternalMeeting", () => ({
  enterExternalMeeting: (channel: unknown, ticket: unknown) => { entered(channel, ticket); return { leave: vi.fn() }; },
  ExternalMeeting: ({ onLeave }: { onLeave: () => void }) => <button type="button" onClick={onLeave}>in the room</button>,
}));
vi.mock("../../realtime/gateway", () => ({ onEvent: (h: typeof handler) => { handler = h; return () => { handler = null; }; } }));
afterEach(() => { cleanup(); forgetWritten(); vi.clearAllMocks(); external.unread.mockImplementation(async () => []); });

const { ExternalChannelsPanel, forgetWritten } = await import("./ExternalChannelsPanel");
const joint = { hostId: "h1", hostName: "North", teamId: "t1", teamName: "Partners", channelId: "c1", channelName: "Joint work", meId: "u-ben" };
const message = (id: string, senderId: string, bodyText: string) => ({ id, senderId, bodyText, sentAt: "2026-12-07T08:00:00Z", reactions: [], isDeleted: false,
  editedAt: null });

describe("channels of other organisations (D92)", () => {
  it("shows the host's posts with names and replies there as oneself", async () => {
    external.members.mockResolvedValue([{ userId: "u-ann", displayName: "Ann", email: null, role: 0 }]);
    external.posts.mockResolvedValue([{ postId: "p1", subject: null, post: message("m1", "u-ann", "Welcome, partners"), replyCount: 0, lastActivityAt: "", replies: [] }]);
    external.reply.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("Welcome, partners")).toBeTruthy();
    expect(await screen.findByText("Ann")).toBeTruthy();
    expect(screen.getByText(/hosted by North/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Reply"), { target: { value: "Thanks from South" } });
    fireEvent.submit(screen.getByLabelText("Reply").closest("form")!);
    await waitFor(() => expect(external.reply).toHaveBeenCalledWith(joint, "p1", "Thanks from South", []));
  });

  it("follows the host's channel as soon as its activity is told, not only every minute (T-073)", async () => {
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    await waitFor(() => expect(external.posts).toHaveBeenCalledTimes(1));
    handler?.({ type: "channel.external.activity", payload: { hostId: "h2", channelId: "c1" } });
    handler?.({ type: "channel.external.activity", payload: { hostId: "h1", channelId: "c1" } });
    await waitFor(() => expect(external.posts).toHaveBeenCalledTimes(2));
  });

  it("edits and deletes only one's own messages there, and likes others' (T-073)", async () => {
    external.members.mockResolvedValue([{ userId: "u-ann", displayName: "Ann", email: null, role: 0 }, { userId: "u-ben", displayName: "Ben", email: null, role: 1 }]);
    external.posts.mockResolvedValue([{ postId: "p1", subject: null, post: message("m1", "u-ann", "Welcome, partners"), replyCount: 1, lastActivityAt: "",
      replies: [message("m2", "u-ben", "Thanks")] }]);
    external.edit.mockResolvedValue({}); external.react.mockResolvedValue({}); external.remove.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    await screen.findByText("Thanks");
    expect(screen.getAllByRole("button", { name: "Edit" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.change(screen.getByLabelText("Edit"), { target: { value: "Many thanks" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(external.edit).toHaveBeenCalledWith(joint, "p1", "m2", "Many thanks"));
    fireEvent.click(screen.getAllByRole("button", { name: "Like (0)" })[0]!);
    await waitFor(() => expect(external.react).toHaveBeenCalledWith(joint, "p1", "m1", "👍", true));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(external.remove).toHaveBeenCalledWith(joint, "p1", "m2"));
  });

  it("counts one's unread mentions per channel and clears them on opening it (T-073)", async () => {
    const other = { ...joint, channelId: "c2", channelName: "Second" };
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([]);
    external.markRead.mockResolvedValue({});
    external.unread.mockImplementation(async () => [{ id: "a1", channelId: "c2" }, { id: "a2", channelId: "c2" }]);
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint, other]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByLabelText("2 new for you")).toBeTruthy();
    expect(external.unread).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole("button", { name: /Second/ }));
    await waitFor(() => expect(external.markRead).toHaveBeenCalledWith(other));
  });

  it("marks a channel with something new until it is opened, and keeps it read while it is open (T-954)", async () => {
    const other = { ...joint, channelId: "c2", channelName: "Second", unread: true };
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([]);
    external.markRead.mockResolvedValue({});
    const client = new QueryClient();
    const view = (channels: typeof other[]) => <QueryClientProvider client={client}><ExternalChannelsPanel channels={channels} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>;
    const { rerender } = render(view([{ ...joint, unread: false }, other]));
    expect(screen.getAllByLabelText("Unread posts")).toHaveLength(1);
    expect(external.markRead).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: /Second/ }));
    await waitFor(() => expect(external.markRead).toHaveBeenCalledWith(other));
    expect(screen.queryByLabelText("Unread posts")).toBeNull();
    rerender(view([{ ...joint, unread: true }, { ...other, unread: false }]));
    expect(screen.getByLabelText("Unread posts")).toBeTruthy();
    expect(external.markRead).toHaveBeenCalledTimes(1);
  });

  it("keeps what is written for one organisation's channel out of another's, also when it cannot be sent (BUG-362)", async () => {
    const other = { ...joint, hostId: "h2", hostName: "East", channelId: "c2", channelName: "Second" };
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([]);
    let fail: (error: Error) => void = () => undefined;
    external.post.mockReturnValueOnce(new Promise((_, reject) => { fail = reject; }));
    const show = () => render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint, other]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    const box = () => screen.getByLabelText<HTMLTextAreaElement>("Start a post");
    show();
    fireEvent.click(screen.getByRole("button", { name: /Joint work/ }));
    fireEvent.change(box(), { target: { value: "Only for North" } });
    fireEvent.change(screen.getByLabelText("Attach a file"), { target: { files: [new File(["x"], "north.txt")] } });
    fireEvent.click(screen.getByRole("button", { name: /Second/ }));
    expect(box().value).toBe("");
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Post" }).disabled).toBe(true);
    // Back there, the text is; sent from there and refused after moving on, it comes back there.
    fireEvent.click(screen.getByRole("button", { name: /Joint work/ }));
    expect(box().value).toBe("Only for North");
    fireEvent.click(screen.getByRole("button", { name: "Post" }));
    await waitFor(() => expect(external.post).toHaveBeenCalledWith(joint, "Only for North", []));
    fireEvent.click(screen.getByRole("button", { name: /Second/ }));
    fail(new Error("offline"));
    await screen.findByRole("alert");
    expect(box().value).toBe("");
    cleanup();
    show();
    fireEvent.click(screen.getByRole("button", { name: /Joint work/ }));
    expect(box().value).toBe("Only for North");
  });

  it("attaches a file to a reply through the host and opens the channel's files (T-073)", async () => {
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([{ postId: "p1", subject: null, replyCount: 0, lastActivityAt: "", replies: [],
      post: { ...message("m1", "u-ann", "Numbers"), attachments: [{ fileId: "f1", name: "north.txt", size: 10, contentType: "text/plain", inline: false }] } }]);
    external.upload.mockResolvedValue("f2");
    external.reply.mockResolvedValue({});
    external.open.mockResolvedValue("blob:x");
    URL.revokeObjectURL = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: /north\.txt/ }));
    await waitFor(() => expect(external.open).toHaveBeenCalledWith(joint, "f1"));
    const file = new File(["from South"], "south.txt", { type: "text/plain" });
    fireEvent.change(screen.getAllByLabelText("Attach a file")[0]!, { target: { files: [file] } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(external.reply).toHaveBeenCalledWith(joint, "p1", "", ["f2"]));
    expect(external.upload).toHaveBeenCalledWith(joint, file);
  });

  it("joins a live meeting of the host's channel with a ticket asked through the host (T-073)", async () => {
    external.members.mockResolvedValue([]);
    external.posts.mockResolvedValue([{ postId: "p9", subject: "Joint sync", replyCount: 0, lastActivityAt: "", replies: [], meetingId: "mt1", meetingLive: true,
      post: message("m9", "u-ann", "Joint sync") }]);
    external.joinMeeting.mockResolvedValue({ postId: "p9", meetingId: "mt1", title: "Joint sync", call: { id: "call1" } });
    const ticket = { callId: "call1", ticket: "t", signalUrl: "wss://node/ws", participant: "u-ben", expiresAt: "" };
    external.ticket.mockResolvedValue(ticket);
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Join the meeting" }));
    await waitFor(() => expect(entered).toHaveBeenCalledWith(joint, ticket));
    expect(external.joinMeeting).toHaveBeenCalledWith(joint, "p9");
    expect(external.ticket).toHaveBeenCalledWith(joint, "call1");
    fireEvent.click(await screen.findByRole("button", { name: "in the room" }));
    expect(await screen.findByRole("button", { name: "Join the meeting" })).toBeTruthy();
  });
});
