import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { ScheduledPost } from "../../api/scheduledPosts";
import { localInput, setReaderClock } from "../../format";
import { ChannelPosts } from "./ChannelPosts";
import { ScheduledPosts } from "./ScheduledPosts";

vi.mock("../../api/client", () => ({ ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { when?: string; post?: string }) => values?.when ?? values?.post ? `${key}:${values?.when ?? values?.post}` : key, i18n: { language: "en" } }) }));
vi.mock("../chat/RichEditor", () => import("../chat/richEditorStub"));
afterEach(cleanup);

const HOUR = 3_600_000;
const later = () => localInput(new Date(Date.now() + 5 * HOUR));
const message = { id: "m1", conversationId: "p1", sequence: 1, changeSequence: 1, senderId: "ann", clientMessageId: "m1", kind: 0, bodyHtml: "", bodyText: "who is on duty?", importance: 0, event: null,
  reactions: [], sentAt: "2026-12-14T09:00:00Z", editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [] };
const base = { loading: false, nameOf: (id: string) => id, formatTime: () => "today", canPost: true, canReply: true, onShowAllReplies: vi.fn(), onOrderChange: vi.fn(), newestFirst: false,
  currentUserId: "me", posts: [{ postId: "p1", subject: null, post: message, replyCount: 0, replies: [] }] };
const waiting: ScheduledPost = { id: "s1", teamId: "t1", channelId: "c1", postId: null, teamName: "T", channelName: "C", postTitle: null, subject: "Plan", text: "Monday & more", html: null,
  sendAt: new Date(Date.now() + HOUR).toISOString(), status: 0, failureCode: null, failureReason: null, announcementColor: null, files: [], alsoToChannel: false, repliesLimited: false, importance: 0 };
const row = { formatTime: () => "soon", onUpdate: vi.fn(async () => undefined), onSendNow: vi.fn(async () => undefined), onDelete: vi.fn(async () => undefined) };

describe("scheduling in a channel (T-986)", () => {
  it("schedules a post with its subject for the chosen time instead of sending it", async () => {
    const onPost = vi.fn(async () => undefined);
    const onSchedule = vi.fn(async () => undefined);
    render(<ChannelPosts {...base} canReply={false} onPost={onPost} onReply={vi.fn()} scheduled={{ items: [], onSchedule, onDelete: row.onDelete }} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.subject" }), { target: { value: "Plan" } });
    fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "hello" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.sendLater" }));
    // A time that has passed is refused, and nothing is sent.
    fireEvent.change(screen.getByLabelText("composer.sendAt"), { target: { value: "2020-01-01T09:00" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.schedule" }));
    expect((await screen.findByRole("alert")).textContent).toBe("posts.scheduleTimeInvalid");
    const at = later();
    fireEvent.change(screen.getByLabelText("composer.sendAt"), { target: { value: at } });
    fireEvent.click(screen.getByRole("button", { name: "composer.schedule" }));
    await waitFor(() => expect(onSchedule).toHaveBeenCalledTimes(1));
    expect(onSchedule).toHaveBeenCalledWith(expect.objectContaining({ postId: null, subject: "Plan", text: "hello", sendAt: new Date(at).toISOString() }));
    expect(onPost).not.toHaveBeenCalled();
  });

  it("takes the time typed as one on the clock chosen in Settings, not the browser's (BUG-344)", async () => {
    setReaderClock({ timeZone: "Pacific/Kiritimati", hourCycle: null }); // UTC+14, no machine that runs the tests is there
    try {
      const onSchedule = vi.fn(async () => undefined);
      render(<ChannelPosts {...base} canReply={false} onPost={vi.fn()} onReply={vi.fn()} scheduled={{ items: [], onSchedule, onDelete: row.onDelete }} />);
      fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
      fireEvent.change(screen.getByRole("textbox", { name: "posts.message" }), { target: { value: "hello" } });
      fireEvent.click(screen.getByRole("button", { name: "composer.sendLater" }));
      fireEvent.change(screen.getByLabelText("composer.sendAt"), { target: { value: "2090-05-02T09:00" } });
      fireEvent.click(screen.getByRole("button", { name: "composer.schedule" }));
      await waitFor(() => expect(onSchedule).toHaveBeenCalledWith(expect.objectContaining({ sendAt: "2090-05-01T19:00:00.000Z" })));
    } finally { setReaderClock(null); }
  });

  it("schedules a reply, and one that was refused comes back still to be scheduled", async () => {
    const onReply = vi.fn(async () => undefined);
    const onSchedule = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValue(undefined);
    render(<ChannelPosts {...base} canPost={false} onPost={vi.fn()} onReply={onReply} scheduled={{ items: [], onSchedule, onDelete: row.onDelete }} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.reply" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.replyLabel" }), { target: { value: "me" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.sendLater" }));
    fireEvent.click(screen.getByRole("button", { name: "posts.scheduleReply" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    fireEvent.click(await screen.findByRole("button", { name: "posts.scheduleReply" }));
    await waitFor(() => expect(onSchedule).toHaveBeenCalledTimes(2));
    expect(onSchedule).toHaveBeenLastCalledWith(expect.objectContaining({ postId: "p1", text: "me", alsoToChannel: false }));
    expect(onReply).not.toHaveBeenCalled();
  });

  it("offers no time where scheduling is not possible", () => {
    render(<ChannelPosts {...base} onPost={vi.fn()} onReply={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.start" }));
    expect(screen.queryByRole("button", { name: "composer.sendLater" })).toBeNull();
  });

  it("changes the text and keeps the exact time when only the text changed", async () => {
    render(<ScheduledPosts items={[waiting]} {...row} />);
    fireEvent.click(screen.getByRole("button", { name: "posts.edit" }));
    const text = screen.getByRole<HTMLTextAreaElement>("textbox", { name: "posts.scheduledText" });
    expect(text.value).toBe("<p>Monday &amp; more</p>");
    fireEvent.change(text, { target: { value: "Tuesday" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.saveEdit" }));
    await waitFor(() => expect(row.onUpdate).toHaveBeenCalledWith("s1", "Plan", "Tuesday", "Tuesday", waiting.sendAt));
  });

  it("says why one was not sent, and sends, reschedules or deletes it", async () => {
    render(<ScheduledPosts items={[{ ...waiting, status: 2, failureReason: "The channel is archived." }]} {...row} />);
    const list = within(screen.getByRole("region", { name: "posts.scheduled" }));
    expect(list.getByText("The channel is archived.")).toBeTruthy();
    fireEvent.click(list.getByRole("button", { name: "posts.sendNow" }));
    await waitFor(() => expect(row.onSendNow).toHaveBeenCalledWith("s1"));
    await waitFor(() => expect(list.getByRole<HTMLButtonElement>("button", { name: "posts.delete" }).disabled).toBe(false));
    fireEvent.click(list.getByRole("button", { name: "posts.delete" }));
    await waitFor(() => expect(row.onDelete).toHaveBeenCalledWith("s1"));
    expect(list.getByRole("button", { name: "chat.scheduleAgain" })).toBeTruthy();
  });
});
