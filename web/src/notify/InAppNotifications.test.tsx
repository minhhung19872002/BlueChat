import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { clearNotifications } from "../test/clearNotifications";
import { notification } from "antd";
import { InAppNotifications } from "./InAppNotifications";
import { useActiveCall } from "../media/activeCall";
import type { MyPresence } from "../api/presence";
import { keepMyPresence } from "../presence/myPresence";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, string>) => values?.name ? `${key}:${values.name}` : key }), initReactI18next: { type: "3rdParty", init: () => undefined } }));
type Handler = (event: { type: string; payload?: unknown }) => void;
const handlers = new Set<Handler>();
const handler = { call: (event: Parameters<Handler>[0]) => handlers.forEach((item) => item(event)) };
vi.mock("../realtime/gateway", () => ({ onEvent: (next: Handler) => { handlers.add(next); return () => { handlers.delete(next); }; } }));
const { latestActivity, chatMessageNotice, playChime, sound } = vi.hoisted(() => ({ latestActivity: vi.fn(), chatMessageNotice: vi.fn(), playChime: vi.fn(), sound: { on: true, urgent: true, muteAll: false, preview: true, duringCalls: true } }));
vi.mock("../api/activityBadge", () => ({ latestActivity, chatMessageNotice }));
vi.mock("./chime", () => ({ playChime }));
vi.mock("../store/session", () => {
  const state = () => ({ me: { userId: "me" }, settings: { notificationSound: sound.on, urgentSound: sound.urgent, muteAllNotifications: sound.muteAll, notificationPreview: sound.preview, notificationsDuringCalls: sound.duringCalls } });
  return { useSession: Object.assign((pick: (s: ReturnType<typeof state>) => unknown) => pick(state()), { getState: state }) };
});
afterEach(async () => { cleanup(); await clearNotifications(); vi.clearAllMocks(); });

const Where = () => { const at = useLocation(); return <output data-testid="where">{at.pathname + at.search}</output>; };

describe("in-app notifications", () => {
  it("show new activity with a sound outside the Activity page, and nothing on it", async () => {
    latestActivity.mockResolvedValue({ id: "a1", kind: 0, actorName: "Ann", place: "On call", preview: "xem giúp", detail: null });
    const view = render(<MemoryRouter initialEntries={["/chat"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "a1", banner: true } }); await Promise.resolve(); });
    expect(await screen.findByText("activity.text.mention:Ann")).toBeTruthy();
    expect(playChime).toHaveBeenCalledTimes(1);
    // "Activity" only: no pop-up.
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "a2", banner: false } }); await Promise.resolve(); });
    expect(latestActivity).toHaveBeenCalledTimes(1);
    expect(latestActivity).toHaveBeenCalledWith("a1");
    view.unmount();
    sound.on = false;
    render(<MemoryRouter initialEntries={["/activity"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "a1", banner: true } }); await Promise.resolve(); });
    expect(latestActivity).toHaveBeenCalledTimes(1);
  });

  it("name missed calls and meeting invitations rather than \"something happened\" (BUG-085)", async () => {
    sound.on = true;
    latestActivity.mockResolvedValueOnce({ id: "c1", kind: 11, actorName: "Bo", place: null, preview: null, detail: null })
      .mockResolvedValueOnce({ id: "m1", kind: 12, actorName: "Cy", place: null, preview: null, detail: "Budget" });
    render(<MemoryRouter initialEntries={["/chat"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "c1", banner: true } }); await Promise.resolve(); });
    expect(await screen.findByText("activity.text.missedCall:Bo")).toBeTruthy();
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "m1", banner: true } }); await Promise.resolve(); });
    expect(await screen.findByText("activity.text.meetingInvite:Cy")).toBeTruthy();
  });

  it("say who answered, changed or cancelled a meeting, as the feed does (BUG-201)", async () => {
    sound.on = true;
    render(<MemoryRouter initialEntries={["/calendar"]}><InAppNotifications /></MemoryRouter>);
    for (const [kind, detail, key] of [[18, "1|Budget", "meetingAccepted"], [18, "3|Budget", "meetingDeclined"], [19, "Budget", "meetingUpdated"], [20, "Budget", "meetingCancelled"]] as const) {
      latestActivity.mockResolvedValueOnce({ id: `r${kind}${detail}`, kind, actorName: "Bo", place: null, preview: null, detail });
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "x", banner: true } }); await Promise.resolve(); });
      expect(await screen.findByText(`activity.text.${key}:Bo`)).toBeTruthy();
    }
  });

  it("wait in Do not disturb, except from priority contacts (T-891)", async () => {
    sound.on = true;
    notification.destroy();
    keepMyPresence({ setStatus: 2, setStatusUntil: null, priorityAccess: ["boss"], presence: {} } as unknown as MyPresence);
    try {
      latestActivity.mockResolvedValueOnce({ id: "d1", kind: 0, actorId: "gil", actorName: "Gil", place: "Ops", preview: "hi", detail: null })
        .mockResolvedValueOnce({ id: "d2", kind: 0, actorId: "boss", actorName: "Boss", place: "Ops", preview: "hi", detail: null });
      render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "d1", banner: true } }); await Promise.resolve(); });
      await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "u5", remaining: 9 } }); await Promise.resolve(); });
      expect(screen.queryByText("activity.text.mention:Gil")).toBeNull();
      expect(playChime).not.toHaveBeenCalled();
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "d2", banner: true } }); await Promise.resolve(); });
      expect(await screen.findByText("activity.text.mention:Boss")).toBeTruthy();
      expect(playChime).toHaveBeenCalledTimes(1);
    } finally {
      keepMyPresence({ setStatus: null, setStatusUntil: null, priorityAccess: [], presence: {} } as unknown as MyPresence);
    }
  });

  it("let an urgent message through during a call, and leave channel posts to the feed (BUG-205)", async () => {
    sound.on = true;
    sound.duringCalls = false;
    useActiveCall.getState().set("call-chat");
    notification.destroy();
    chatMessageNotice.mockReset().mockResolvedValue({ sender: "Gil", text: "Server down", mentionsMe: false });
    const message = (sequence: number, importance: number, more = {}) => ({ type: "chat.message.created", payload: { conversationId: "c7", ...more, message: { sequence, senderId: "gil", kind: 0, isDeleted: false, importance } } });
    try {
      render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => { handler.call(message(1, 0)); handler.call(message(2, 2, { inChannel: true })); await Promise.resolve(); });
      expect(chatMessageNotice).not.toHaveBeenCalled();
      await act(async () => { handler.call(message(3, 2)); await Promise.resolve(); });
      expect(await screen.findByText("Server down")).toBeTruthy();
      expect(chatMessageNotice).toHaveBeenCalledTimes(1);
      expect(playChime).toHaveBeenCalledTimes(1);
    } finally {
      sound.duringCalls = true;
      useActiveCall.getState().set(null);
    }
  });

  it("wait during a call when notifications during calls are off; missed calls and urgent messages still come (T-501)", async () => {
    sound.on = true;
    sound.duringCalls = false;
    useActiveCall.getState().set("call-chat");
    notification.destroy(); // pop-ups of earlier tests stay in the page
    try {
      latestActivity.mockResolvedValueOnce({ id: "a9", kind: 0, actorName: "Dee", place: "Ops", preview: "hi", detail: null })
        .mockResolvedValueOnce({ id: "c9", kind: 11, actorName: "Eli", place: null, preview: null, detail: null });
      render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "a9", banner: true } }); await Promise.resolve(); });
      await act(async () => { handler.call({ type: "reminder.due", payload: { messageId: "m9", conversationId: "x", preview: "Pay", banner: true } }); await Promise.resolve(); });
      expect(screen.queryByText("activity.text.mention:Dee")).toBeNull();
      expect(screen.queryByText("notify.reminderDue")).toBeNull();
      expect(playChime).not.toHaveBeenCalled();
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "c9", banner: true } }); await Promise.resolve(); });
      expect(await screen.findByText("activity.text.missedCall:Eli")).toBeTruthy();
      expect(playChime).toHaveBeenCalledTimes(1);
      await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m1", remaining: 9 } }); await Promise.resolve(); });
      expect((await screen.findAllByText("notify.urgentReminder")).length).toBeGreaterThan(0);
      expect(playChime).toHaveBeenCalledTimes(2);
      cleanup();
      // Out of the call, everything shows again.
      useActiveCall.getState().set(null);
      latestActivity.mockResolvedValueOnce({ id: "a10", kind: 0, actorName: "Fay", place: "Ops", preview: "hi", detail: null });
      render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "a10", banner: true } }); await Promise.resolve(); });
      expect(await screen.findByText("activity.text.mention:Fay")).toBeTruthy();
    } finally {
      sound.duringCalls = true;
      useActiveCall.getState().set(null);
    }
  });

  it("tell about a scheduled message that was not sent, wherever the person is (BUG-241)", async () => {
    render(<MemoryRouter initialEntries={["/calendar"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.scheduled.failed", payload: { id: "s1", conversationId: "c1", code: "x", text: "see you at 9" } }); await Promise.resolve(); });
    expect(await screen.findByText("notify.scheduledFailed")).toBeTruthy();
    expect(screen.getByText("“see you at 9” notify.scheduledFailedBody")).toBeTruthy();
  });

  it("say that a scheduled channel post was not sent, and lead to its channel (T-986)", async () => {
    render(<MemoryRouter initialEntries={["/calendar"]}><InAppNotifications /><Where /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.scheduled.failed", payload: { id: "s1", conversationId: "ch1", teamId: "t1", channelId: "ch1", code: "x", text: "plan" } }); await Promise.resolve(); });
    fireEvent.click(await screen.findByText("notify.scheduledPostFailed"));
    expect(screen.getByText("“plan” notify.scheduledPostFailedBody")).toBeTruthy();
    expect(screen.getByTestId("where").textContent).toBe("/teams?team=t1&channel=ch1");
  });

  it("ring again with each urgent reminder, with a pop-up outside Chat (T-032)", async () => {
    sound.on = true;
    const view = render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m1", remaining: 9 } }); await Promise.resolve(); });
    expect(await screen.findByText("notify.urgentReminder")).toBeTruthy();
    expect(playChime).toHaveBeenCalledTimes(1);
    view.unmount();
    render(<MemoryRouter initialEntries={["/chat"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m1", remaining: 8 } }); await Promise.resolve(); });
    expect(playChime).toHaveBeenCalledTimes(2);
  });

  it("sound urgent reminders with other sounds off, unless urgent sounds are off too (T-571)", async () => {
    sound.on = false;
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m1", remaining: 9 } }); await Promise.resolve(); });
    expect(playChime).toHaveBeenCalledTimes(1);
    cleanup();
    sound.urgent = false;
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m2", remaining: 9 } }); await Promise.resolve(); });
    expect(playChime).toHaveBeenCalledTimes(1);
    sound.on = true;
    sound.urgent = true;
  });

  it("let only calls and meetings through when all notifications are muted (T-572)", async () => {
    sound.muteAll = true;
    latestActivity.mockResolvedValueOnce({ id: "a1", kind: 5, actorName: "An", place: "Chat", preview: "hi" })
      .mockResolvedValueOnce({ id: "a2", kind: 11, actorName: "Binh", place: null, preview: null });
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "a1" } }); await Promise.resolve(); await Promise.resolve(); });
    await act(async () => { handler.call({ type: "chat.urgent.reminder", payload: { conversationId: "c1", messageId: "m1", remaining: 9 } }); await Promise.resolve(); });
    expect(playChime).not.toHaveBeenCalled();
    await act(async () => { handler.call({ type: "activity.new", payload: { id: "a2" } }); await Promise.resolve(); await Promise.resolve(); });
    expect(playChime).toHaveBeenCalledTimes(1);
    sound.muteAll = false;
  });

  it("show a chat message from someone else outside Chat, but not one that mentions the user", async () => {
    sound.on = true;
    chatMessageNotice.mockResolvedValueOnce({ sender: "Ann", text: "xin chào", mentionsMe: false }).mockResolvedValueOnce({ sender: "Ann", text: "@me", mentionsMe: true });
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    const created = (sequence: number) => ({ type: "chat.message.created", payload: { conversationId: "c1", message: { sequence, senderId: "ann", kind: 0, isDeleted: false } } });
    await act(async () => { handler.call(created(5)); await Promise.resolve(); });
    expect(await screen.findByText("xin chào")).toBeTruthy();
    await act(async () => { handler.call(created(6)); await Promise.resolve(); await Promise.resolve(); });
    expect(screen.queryByText("@me")).toBeNull();
    expect(chatMessageNotice).toHaveBeenCalledWith("c1", 5, "ann", "me");
  });

  it("say which chat of several people a message is from (T-940)", async () => {
    sound.on = true;
    chatMessageNotice.mockResolvedValueOnce({ sender: "Ann", text: "hàng về", mentionsMe: false, place: "Kho" });
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.message.created", payload: { conversationId: "c1", message: { sequence: 12, senderId: "ann", kind: 0, isDeleted: false } } }); await Promise.resolve(); });
    expect(await screen.findByText("Ann · Kho")).toBeTruthy();
  });

  it("say who wrote but not what when message previews are off (T-358)", async () => {
    sound.preview = false;
    chatMessageNotice.mockResolvedValueOnce({ sender: "Quang", text: "the salary sheet", mentionsMe: false });
    render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
    await act(async () => { handler.call({ type: "chat.message.created", payload: { conversationId: "c1", message: { sequence: 9, senderId: "ann", kind: 0, isDeleted: false } } }); await Promise.resolve(); });
    expect(await screen.findByText("Quang")).toBeTruthy();
    expect(screen.getAllByText("notify.newMessage").length).toBeGreaterThan(0);
    expect(screen.queryByText("the salary sheet")).toBeNull();
    sound.preview = true;
  });

  it("leave alone the messages of the chat of the call the user is in: the call shows them (BUG-112)", async () => {
    sound.on = true;
    useActiveCall.getState().set("call-chat");
    try {
      chatMessageNotice.mockResolvedValue({ sender: "Ann", text: "trong cuộc gọi", mentionsMe: false });
      render(<MemoryRouter initialEntries={["/calls"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => {
        handler.call({ type: "chat.message.created", payload: { conversationId: "call-chat", message: { sequence: 3, senderId: "ann", kind: 0, isDeleted: false } } });
        await Promise.resolve(); await Promise.resolve();
      });
      expect(screen.queryByText("trong cuộc gọi")).toBeNull();
      expect(playChime).not.toHaveBeenCalled();
      // Another chat still pops up.
      await act(async () => {
        handler.call({ type: "chat.message.created", payload: { conversationId: "other", message: { sequence: 4, senderId: "ann", kind: 0, isDeleted: false } } });
        await Promise.resolve();
      });
      expect(await screen.findByText("trong cuộc gọi")).toBeTruthy();
    } finally {
      useActiveCall.getState().set(null);
    }
  });

  it("leave alone the replies in the thread of the channel meeting the user is in: the call shows them (BUG-121)", async () => {
    sound.on = true;
    useActiveCall.getState().set("post-1");
    try {
      latestActivity.mockResolvedValueOnce({ id: "r1", kind: 2, actorName: "Ann", place: "Team · General", preview: "in the meeting", detail: null, postId: "post-1", conversationId: null })
        .mockResolvedValueOnce({ id: "r2", kind: 2, actorName: "Ann", place: "Team · General", preview: "elsewhere", detail: null, postId: "post-2", conversationId: null });
      render(<MemoryRouter initialEntries={["/teams"]}><InAppNotifications /></MemoryRouter>);
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "r1", banner: true } }); await Promise.resolve(); await Promise.resolve(); });
      expect(screen.queryByText(/in the meeting/)).toBeNull();
      expect(playChime).not.toHaveBeenCalled();
      await act(async () => { handler.call({ type: "activity.new", payload: { id: "r2", banner: true } }); await Promise.resolve(); });
      expect(await screen.findByText(/elsewhere/)).toBeTruthy();
    } finally {
      useActiveCall.getState().set(null);
    }
  });
});
