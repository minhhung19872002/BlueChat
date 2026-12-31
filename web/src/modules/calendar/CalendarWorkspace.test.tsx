import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { MyPresence } from "../../api/presence";
import { keepMyPresence } from "../../presence/myPresence";
import "../../i18n";

const list = vi.fn();
const respond = vi.fn((_id: string, _r: number, _note?: string, _occurrence?: string) => Promise.resolve({}));
const create = vi.fn();
const options = vi.fn();
const setOptions = vi.fn((_id: string, o: unknown) => Promise.resolve(o));
const cancelOccurrence = vi.fn((_id: string, _at: string) => Promise.resolve({}));
const editOccurrence = vi.fn((_id: string, _at: string, _change: object) => Promise.resolve({}));
const moveOccurrence = vi.fn((_id: string, _at: string, _start: Date, _end: Date) => Promise.resolve({}));
const setShowAs = vi.fn();
const setCategories = vi.fn((_id: string, _c: string[]) => Promise.resolve({}));
const cancelMeeting = vi.fn((_id: string) => Promise.resolve({}));
const removeFromCalendar = vi.fn((_id: string) => Promise.resolve(true));
const forward = vi.fn((_id: string, _ids: string[], _note: string | null) => Promise.resolve({}));
const availability = vi.fn((_ids: string[], _from: string, _to: string, _except?: string) => Promise.resolve([] as unknown[]));
const update = vi.fn((_id: string, _body: unknown) => Promise.resolve({}));
// jsdom has no DragEvent: a mouse event carries clientY the same way.
if (!("DragEvent" in window)) Object.defineProperty(window, "DragEvent", { value: class extends MouseEvent {}, configurable: true });
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { joinInfo: (id: string) => joinInfo(id), setShowAs: (id: string, v: number) => setShowAs(id, v), setCategories: (id: string, c: string[]) => setCategories(id, c), availability: (ids: string[], from: string, to: string, except?: string) => availability(ids, from, to, except),
    update: (id: string, body: unknown) => update(id, body), list: (from: Date, to: Date) => list(from, to), respond: (id: string, r: number, note?: string, occurrence?: string) => occurrence ? respond(id, r, note, occurrence) : note === undefined ? respond(id, r) : respond(id, r, note), create: (i: unknown) => create(i), cancel: (id: string) => cancelMeeting(id), removeFromCalendar: (id: string) => removeFromCalendar(id),
    forward: (id: string, ids: string[], note: string | null) => forward(id, ids, note),
    options: () => options(), setOptions: (id: string, o: unknown) => setOptions(id, o),
    cancelOccurrence: (id: string, at: string) => cancelOccurrence(id, at),
    editOccurrence: (id: string, at: string, change: object) => editOccurrence(id, at, change),
    moveOccurrence: (id: string, at: string, start: Date, end: Date) => moveOccurrence(id, at, start, end),
    following: (id: string, at: string) => following(id, at), changeFollowing: (id: string, at: string, body: unknown) => changeFollowing(id, at, body),
    cancelFollowing: (id: string, at: string) => cancelFollowing(id, at),
    get: (id: string) => getMeeting(id), recap: (id: string) => getRecap(id) },
}));
const following = vi.fn((_id: string, _at: string): Promise<unknown> => Promise.reject(new Error("not found")));
const changeFollowing = vi.fn((_id: string, _at: string, _body: unknown) => Promise.resolve({}));
const cancelFollowing = vi.fn((_id: string, _at: string) => Promise.resolve({}));
const joinInfo = vi.fn((_id: string) => Promise.resolve({ joinCode: "123456789012", link: "https://chat.test/meet/123456789012#k=S3cret", passcode: null, canRenew: false }));
const getRecap = vi.fn((_id: string): Promise<unknown> => Promise.reject(new Error("not found")));
const getMeeting = vi.fn((_id: string): Promise<unknown> => Promise.reject(new Error("forbidden")));
vi.mock("./RecapDialog", () => ({ RecapDialog: ({ meeting, onClose }: { meeting: { id: string; title: string }; onClose: () => void }) =>
  <div role="dialog" aria-label={`Recap ${meeting.title}`}><button type="button" onClick={onClose}>Close recap</button></div> }));
vi.mock("./MeetingNotesDialog", () => ({ MeetingNotesDialog: ({ meeting, onClose }: { meeting: { id: string; title: string }; onClose: () => void }) =>
  <div role="dialog" aria-label={`Notes ${meeting.title}`}><button type="button" onClick={onClose}>Close notes</button></div> }));
vi.mock("./EventQaSheet", () => ({ EventQaSheet: ({ meetingId, organizer }: { meetingId: string; organizer: boolean }) =>
  <aside aria-label="Event Q&A">{meetingId}:{String(organizer)}</aside> }));
const eventChat = vi.fn((_id: string) => Promise.resolve({ conversationId: "staff-chat" }));
const sharedWithMe = vi.fn<() => Promise<unknown[]>>(() => Promise.resolve([]));
const sharedEvents = vi.fn<(owner: string) => Promise<unknown[]>>(() => Promise.resolve([]));
vi.mock("../../api/calendars", () => ({ calendarsApi: { sharedWithMe: () => sharedWithMe(), events: (owner: string) => sharedEvents(owner) } }));
vi.mock("../../api/townhalls", () => ({ townHallsApi: { start: vi.fn(), eventChat: (id: string) => eventChat(id) } }));
const people = vi.fn((_q: string) => Promise.resolve([] as unknown[]));
const chatWith = vi.fn((_user: string) => Promise.resolve({ id: "direct-1" }));
vi.mock("../../api/search", () => ({ searchApi: { chatWith: (user: string) => chatWith(user) } }));
vi.mock("../../api/client", () => ({ api: { people: (q: string) => people(q), teams: () => Promise.resolve([
  { id: "t1", name: "Ops", archived: false, channels: [{ id: "c1", name: "General", type: 0 }, { id: "c2", name: "Secret", type: 1 }] },
]) } }));
const holidays = vi.fn(() => Promise.resolve([] as { id: string; name: string; date: string; yearly: boolean }[]));
vi.mock("../../api/holidays", async (original) => ({
  ...(await original<typeof import("../../api/holidays")>()),
  holidaysApi: { list: () => holidays() },
}));
const live = vi.hoisted(() => new Set<(event: unknown) => void>());
vi.mock("../../realtime/gateway", () => ({ onEvent: (next: (event: unknown) => void) => { live.add(next); return () => { live.delete(next); }; } }));
const prepare = vi.fn((_chat: string, _title: string) => undefined);
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ prepare, inCall: false }) }));
const session = vi.hoisted(() => ({ me: { userId: "me" } as Record<string, unknown>, settings: { timeZone: "Asia/Ho_Chi_Minh", weekStart: 1 } }));
vi.mock("../../store/session", () => ({
  useSession: (select: (s: unknown) => unknown) => select(session),
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); localStorage.removeItem("bc.calendar.view"); });

const { CalendarWorkspace } = await import("./CalendarWorkspace");

const meeting = (over: object) => ({
  id: "m1", title: "Sprint review", descriptionHtml: null, startAt: "", endAt: "", timeZone: "Asia/Ho_Chi_Minh", recurrence: null, type: 0,
  organizerId: "boss", conversationId: "chat-m1", joinCode: "123456789012", sequence: 0, cancelled: false, myResponse: 0, invitees: [], ...over,
});

const Where = () => <p>{useLocation().search}</p>;
const renderCalendar = () => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CalendarWorkspace /></MemoryRouter></QueryClientProvider>);

/** Opens "More" on a meeting's row (T-947): the less used actions stand there. */
const openMore = async (title: string) => fireEvent.click(within((await screen.findByText(title)).closest("li")!).getByRole("button", { name: "More" }));

describe("calendar", () => {
  // Most of these read the day's list; the time grid, on by default, has tests of its own.
  beforeEach(() => { localStorage.setItem("bc.calendar.timeline", "0"); });
  it("opens a recap from its link, and says so when the meeting does not let me in (T-878)", async () => {
    getMeeting.mockResolvedValueOnce(meeting({ id: "m9", title: "Retro" }));
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar?recap=m9"]}><Routes>
      <Route path="/calendar" element={<><CalendarWorkspace /><Where /></>} /></Routes></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("dialog", { name: "Recap Retro" })).toBeTruthy();
    expect(getMeeting).toHaveBeenCalledWith("m9");
    fireEvent.click(screen.getByRole("button", { name: "Close recap" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Recap Retro" })).toBeNull());
    expect(screen.queryByText("?recap=m9")).toBeNull();
    cleanup();
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar?recap=x1"]}><CalendarWorkspace /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText(/You don't have access to this recap/)).toBeTruthy();
  });

  it("opens the notes someone mentioned me in, and says so when I can no longer (T-982)", async () => {
    getMeeting.mockResolvedValueOnce(meeting({ id: "m9", title: "Retro" }));
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar?notes=m9"]}><Routes>
      <Route path="/calendar" element={<><CalendarWorkspace /><Where /></>} /></Routes></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("dialog", { name: "Notes Retro" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Close notes" }));
    await waitFor(() => expect(screen.queryByText("?notes=m9")).toBeNull());
    expect(screen.queryByRole("dialog", { name: "Notes Retro" })).toBeNull();
    cleanup();
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar?notes=x1"]}><CalendarWorkspace /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText(/can no longer open this meeting's notes/)).toBeTruthy();
  });

  it("looks again when a meeting of mine changes elsewhere (BUG-199)", async () => {
    list.mockResolvedValue([]);
    renderCalendar();
    await waitFor(() => expect(list).toHaveBeenCalledTimes(1));
    list.mockResolvedValue([meeting({ startAt: new Date().toISOString(), endAt: new Date(Date.now() + 60_000).toISOString() })]);
    live.forEach((next) => next({ type: "chat.message" }));
    live.forEach((next) => next({ type: "meeting.changed", payload: { meetingId: "m1" } }));
    expect(await screen.findByText("Sprint review")).toBeTruthy();
    expect(list).toHaveBeenCalledTimes(2);
  });

  it("opens a new meeting with Alt+N (T-393)", async () => {
    list.mockResolvedValue([]);
    renderCalendar();
    await screen.findByRole("button", { name: "New meeting" });
    fireEvent.keyDown(window, { code: "KeyN", altKey: true });
    expect(await screen.findByRole("combobox", { name: "Add channel" })).toBeTruthy();
  });

  it("opens a new meeting with Ctrl+Shift+Q too (T-459)", async () => {
    list.mockResolvedValue([]);
    renderCalendar();
    await screen.findByRole("button", { name: "New meeting" });
    fireEvent.keyDown(window, { code: "KeyQ", key: "Q", ctrlKey: true, shiftKey: true });
    expect(await screen.findByRole("combobox", { name: "Add channel" })).toBeTruthy();
  });

  it("offers only the kinds of meeting the policies let me schedule (BUG-134)", async () => {
    list.mockResolvedValue([]);
    session.me = { userId: "me", scheduleMeetings: false, scheduleChannelMeetings: true, webinars: false, townHalls: false };
    try {
      renderCalendar();
      fireEvent.click(await screen.findByRole("button", { name: "New meeting" }));
      expect(screen.queryByRole("button", { name: "New webinar" })).toBeNull();
      expect(screen.queryByRole("button", { name: "New town hall" })).toBeNull();
      // A meeting in a channel only: "no channel" is not a choice.
      const channel = await screen.findByRole("combobox", { name: "Add channel" });
      await waitFor(() => expect((channel as HTMLSelectElement).value).toBe("t1/c1"));
      expect(within(channel).queryByRole("option", { name: "No channel" })).toBeNull();
      cleanup();
      session.me = { userId: "me", scheduleMeetings: false, scheduleChannelMeetings: false };
      renderCalendar();
      expect(await screen.findByRole("button", { name: "New webinar" })).toBeTruthy();
      expect(screen.queryByRole("button", { name: "New meeting" })).toBeNull();
      // Alt+N does nothing for whoever may not schedule a meeting (T-393).
      fireEvent.keyDown(window, { code: "KeyN", altKey: true });
      expect(screen.queryByRole("combobox", { name: "Add channel" })).toBeNull();
    } finally {
      session.me = { userId: "me" };
    }
  });

  it("drags my meeting to a new time on the grid, says who is busy then, and sends the update (T-796)", async () => {
    localStorage.removeItem("bc.calendar.timeline");
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ organizerId: "me", startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T03:00:00Z", // 09:00-10:00 in Hanoi
        invitees: [{ userId: "ann", email: null, displayName: "Ann", required: true, response: 1 }] })]);
      availability.mockResolvedValue([{ userId: "ann", busy: [{ startAt: "2026-12-02T04:30:00Z", endAt: "2026-12-02T05:00:00Z", kind: 0 }] }]);
      renderCalendar();
      await screen.findAllByText("Sprint review");
      const event = screen.getByRole("region", { name: "Time grid" }).querySelector<HTMLElement>(".bc-calendar-timeline-event")!;

      fireEvent.dragStart(event, { clientY: 0 });
      fireEvent.drop(event.parentElement!, { clientY: 11 * 60 * 24 / 30 }); // 11:00 in Hanoi
      expect(await screen.findByText(/Busy then: Ann/)).toBeTruthy();
      expect(availability).toHaveBeenCalledWith(["ann"], "2026-12-02T04:00:00.000Z", "2026-12-02T05:00:00.000Z", "m1");
      expect(update).not.toHaveBeenCalled();
      fireEvent.click(screen.getByRole("button", { name: "Send update" }));
      await waitFor(() => expect(update).toHaveBeenCalledWith("m1", expect.objectContaining({
        title: "Sprint review", startAt: "2026-12-02T04:00:00.000Z", endAt: "2026-12-02T05:00:00.000Z", invitees: [{ userId: "ann", required: true }] })));
      await waitFor(() => expect(screen.queryByText(/Busy then: Ann/)).toBeNull());
    } finally {
      localStorage.removeItem("bc.calendar.timeline");
      vi.useRealTimers();
    }
  });

  it("shows the week on the grid, opens a meeting's row from it and starts a new one at an empty time (T-957)", async () => {
    localStorage.removeItem("bc.calendar.timeline");
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-03T02:00:00Z", endAt: "2026-12-03T03:00:00Z" })]); // Thursday 09:00 in Hanoi
      renderCalendar();
      const grid = await screen.findByRole("region", { name: "Time grid" });
      expect(within(within(grid).getByRole("group", { name: "Choose a day" })).getAllByRole("button")).toHaveLength(7);
      const event = await within(grid).findByRole("button", { name: /^Sprint review, / });
      expect(event.closest<HTMLElement>("[data-day]")!.dataset.day).toBe("3");
      expect(document.querySelector("[data-meeting]")).toBeNull(); // the list is today's
      fireEvent.click(event);
      await waitFor(() => expect((document.activeElement as HTMLElement).dataset.meeting).toBe("m1-2026-12-03T02:00:00Z"));
      fireEvent.click(grid.querySelector("[data-day='4']")!, { clientY: 14.6 * 60 * 24 / 30 });
      expect((await screen.findByLabelText<HTMLInputElement>("Date")).value).toBe("2026-12-04");
      expect(screen.getByLabelText<HTMLInputElement>("Start").value).toBe("14:30");
      cleanup();
      renderCalendar();
      fireEvent.click(await screen.findByRole("checkbox", { name: "Show on a time grid" }));
      expect(screen.queryByRole("region", { name: "Time grid" })).toBeNull();
      expect(localStorage.getItem("bc.calendar.timeline")).toBe("0");
    } finally {
      localStorage.removeItem("bc.calendar.timeline");
      vi.useRealTimers();
    }
  });

  it("shows the day on a time grid at a chosen time scale (T-562)", async () => {
    localStorage.removeItem("bc.calendar.timeline");
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T03:00:00Z" })]); // 09:00-10:00 in Hanoi
      renderCalendar();
      await screen.findAllByText("Sprint review");
      const grid = screen.getByRole("region", { name: "Time grid" });
      const event = [...grid.querySelectorAll<HTMLElement>(".bc-calendar-timeline-event")];
      expect(event.map((e) => e.querySelector("b")!.textContent)).toEqual(["Sprint review"]);
      expect(event[0]!.style.top).toBe(`${9 * 60 * 24 / 30}px`);
      expect(event[0]!.style.height).toBe(`${60 * 24 / 30}px`);
      fireEvent.change(screen.getByRole("combobox", { name: "Time scale" }), { target: { value: "15" } });
      expect(grid.querySelector<HTMLElement>(".bc-calendar-timeline-event")!.style.top).toBe(`${9 * 60 * 24 / 15}px`);
      expect(localStorage.getItem("bc.calendar.scale")).toBe("15");
    } finally {
      localStorage.removeItem("bc.calendar.timeline");
      localStorage.removeItem("bc.calendar.scale");
      vi.useRealTimers();
    }
  });

  it("saves the current view by name, applies it later and deletes it (T-556)", async () => {
    try {
      list.mockResolvedValue([]);
      renderCalendar();
      fireEvent.click(await screen.findByRole("button", { name: "Month" }));
      fireEvent.click(screen.getByRole("checkbox", { name: "Show declined events" }));
      fireEvent.click(screen.getByRole("button", { name: "Saved views" }));
      fireEvent.change(screen.getByRole("textbox", { name: "View name" }), { target: { value: "Overview" } });
      fireEvent.click(screen.getByRole("button", { name: "Save current view" }));
      fireEvent.click(screen.getByRole("button", { name: "Week" }));
      fireEvent.click(screen.getByRole("checkbox", { name: "Show declined events" }));
      fireEvent.click(screen.getByRole("button", { name: "Overview" }));
      expect(screen.getByRole("button", { name: "Month" }).getAttribute("aria-pressed")).toBe("true");
      expect((screen.getByRole("checkbox", { name: "Show declined events" }) as HTMLInputElement).checked).toBe(true);
      fireEvent.click(screen.getByRole("button", { name: "Saved views" }));
      fireEvent.click(screen.getByRole("button", { name: "Delete view Overview" }));
      expect(screen.queryByRole("button", { name: "Overview" })).toBeNull();
      expect(localStorage.getItem("bc.calendar.savedViews")).toBe("[]");
    } finally {
      localStorage.removeItem("bc.calendar.savedViews");
      localStorage.removeItem("bc.calendar.declined");
    }
  });

  it("opens an event's Q&A ahead of it, for webinars and town halls only (T-872)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
        meeting({ id: "w1", title: "Launch webinar", type: 4, startAt: "2026-12-02T05:00:00Z", endAt: "2026-12-02T06:00:00Z" })]);
      renderCalendar();
      const webinar = (await screen.findByText("Launch webinar")).closest("li")!;
      await openMore("Sprint review");
      expect(screen.queryByRole("button", { name: "Q&A" })).toBeNull();
      await openMore("Launch webinar");
      fireEvent.click(within(webinar).getByRole("button", { name: "Q&A" }));
      expect(screen.getByRole("complementary", { name: "Event Q&A" }).textContent).toBe("w1:false");
    } finally {
      vi.useRealTimers();
    }
  });

  it("filters event kinds out of the calendar and remembers it (T-555)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
        meeting({ id: "w1", title: "Launch webinar", type: 4, startAt: "2026-12-02T05:00:00Z", endAt: "2026-12-02T06:00:00Z" })]);
      renderCalendar();
      expect(await screen.findByText("Launch webinar")).toBeTruthy();
      fireEvent.click(screen.getByRole("button", { name: "Filter" }));
      fireEvent.click(screen.getByRole("checkbox", { name: "Webinars" }));
      expect(screen.queryByText("Launch webinar")).toBeNull();
      expect(screen.getByText("Sprint review")).toBeTruthy();
      expect(screen.getByRole("button", { name: "Filter (1 hidden)" })).toBeTruthy();
      expect(localStorage.getItem("bc.calendar.hiddenKinds")).toBe('["webinar"]');
    } finally {
      localStorage.removeItem("bc.calendar.hiddenKinds");
      vi.useRealTimers();
    }
  });

  it("keeps declined meetings off the calendar unless declined events are shown (T-551)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
        meeting({ id: "m9", title: "Skipped sync", myResponse: 3, startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T04:30:00Z" })]);
      renderCalendar();
      expect(await screen.findByText("Sprint review")).toBeTruthy();
      expect(screen.queryByText("Skipped sync")).toBeNull();
      fireEvent.click(screen.getByRole("checkbox", { name: "Show declined events" }));
      expect(await screen.findByText("Skipped sync")).toBeTruthy();
      expect(localStorage.getItem("bc.calendar.declined")).toBe("1");
    } finally {
      localStorage.removeItem("bc.calendar.declined");
      vi.useRealTimers();
    }
  });

  it("answers one occurrence of a series on its own when asked (T-552)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ recurrence: "FREQ=WEEKLY;BYDAY=WE", occurrenceStart: "2026-12-02T02:00:00Z",
        startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" })]);
      renderCalendar();
      expect(await screen.findByText("Every week on Wednesday")).toBeTruthy(); // the rule in words (T-979)
      fireEvent.click(await screen.findByRole("button", { name: "Decline" }));
      await waitFor(() => expect(respond).toHaveBeenCalledWith("m1", 3));
      fireEvent.click(screen.getByRole("checkbox", { name: "Only this occurrence" }));
      fireEvent.click(screen.getByRole("button", { name: "Decline" }));
      await waitFor(() => expect(respond).toHaveBeenCalledWith("m1", 3, undefined, "2026-12-02T02:00:00Z"));
    } finally {
      vi.useRealTimers();
    }
  });

  it("answers with a note for the organiser (T-549)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    try {
      list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" })]);
      renderCalendar();
      fireEvent.click(await screen.findByRole("button", { name: "RSVP with note" }));
      fireEvent.change(screen.getByRole("combobox", { name: "Answer" }), { target: { value: "3" } });
      fireEvent.change(screen.getByRole("textbox", { name: "Note to the organiser" }), { target: { value: " Away that day " } });
      fireEvent.click(screen.getByRole("button", { name: "Confirm" }));
      await waitFor(() => expect(respond).toHaveBeenCalledWith("m1", 3, "Away that day"));
      await waitFor(() => expect(screen.queryByRole("button", { name: "Confirm" })).toBeNull());
      // "Follow" (T-550) is an answer of its own.
      fireEvent.click(screen.getByRole("button", { name: "Follow" }));
      await waitFor(() => expect(respond).toHaveBeenCalledWith("m1", 4));
      await waitFor(() => expect(screen.queryByRole("button", { name: "Confirm" })).toBeNull());
    } finally {
      vi.useRealTimers();
    }
  });

  it("lists the day's meetings, answers an invitation and lets the organiser cancel", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") }); // 10:00 on Wednesday in Hanoi
    list.mockResolvedValue([
      meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
      meeting({ id: "m2", title: "My planning", organizerId: "me", myResponse: 1, startAt: "2026-12-02T07:00:00Z", endAt: "2026-12-02T08:00:00Z" }),
      meeting({ id: "m3", title: "Tomorrow", startAt: "2026-12-03T02:00:00Z", endAt: "2026-12-03T02:30:00Z" }),
    ]);
    renderCalendar();
    expect(await screen.findByText("Sprint review")).toBeTruthy();
    expect(screen.getByText("My planning")).toBeTruthy();
    expect(screen.queryByText("Tomorrow")).toBeNull();
    const [from, to] = list.mock.calls[0] as [Date, Date];
    expect(from.toISOString()).toBe("2026-11-29T17:00:00.000Z"); // Monday 00:00 in Hanoi
    expect(to.getTime() - from.getTime()).toBe(7 * 24 * 3600 * 1000);

    fireEvent.click(screen.getAllByRole("button", { name: "Accept" })[0]!);
    await waitFor(() => expect(respond).toHaveBeenCalledWith("m1", 1));
    await openMore("Sprint review");
    expect(screen.queryByRole("button", { name: "Cancel meeting" })).toBeNull(); // not mine
    await openMore("My planning");
    expect(screen.getAllByRole("button", { name: "Cancel meeting" })).toHaveLength(1);
    fireEvent.click(screen.getAllByRole("button", { name: "Join" })[0]!);
    expect(prepare).toHaveBeenCalledWith("chat-m1", "Sprint review");
    // Alt+Shift+J joins the meeting whose row has the focus (T-395).
    prepare.mockClear();
    const second = screen.getAllByRole("button", { name: "Join" })[1]!;
    const secondTitle = second.closest("li")!.querySelector("strong")!.textContent;
    fireEvent.keyDown(second, { code: "KeyJ", altKey: true, shiftKey: true });
    expect(prepare).toHaveBeenCalledTimes(1);
    expect(prepare.mock.calls[0]![1]).toBe(secondTitle);
    // Ctrl+J joins too; Delete cancels only the organiser's meeting, after the question (T-399).
    prepare.mockClear();
    const first = screen.getAllByRole("button", { name: "Join" })[0]!;
    fireEvent.keyDown(first, { code: "KeyJ", key: "j", ctrlKey: true });
    expect(prepare).toHaveBeenCalledWith("chat-m1", "Sprint review");
    const confirm = vi.fn(() => true);
    vi.stubGlobal("confirm", confirm);
    const mine = screen.getByRole("button", { name: "Cancel meeting" }).closest("li")!;
    const others = [...document.querySelectorAll("li")].filter((li) => li !== mine && li.querySelector("button"));
    for (const li of others) fireEvent.keyDown(li.querySelector("button")!, { key: "Delete", code: "Delete" });
    expect(confirm).not.toHaveBeenCalled();
    fireEvent.keyDown(mine.querySelector("button")!, { key: "Delete", code: "Delete" });
    expect(confirm).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(cancelMeeting).toHaveBeenCalledTimes(1));
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("searches the meetings of the days shown, focused with Alt+Q (T-401)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([
      meeting({ id: "a", title: "Sprint review", startAt: "2026-12-04T02:00:00Z", endAt: "2026-12-04T02:30:00Z" }),
      meeting({ id: "b", title: "Budget planning", startAt: "2026-12-02T08:00:00Z", endAt: "2026-12-02T08:30:00Z" }),
      meeting({ id: "c", title: "Sprint planning", startAt: "2026-12-01T02:00:00Z", endAt: "2026-12-01T02:30:00Z" }),
    ]);
    renderCalendar();
    expect(await screen.findByText("Budget planning")).toBeTruthy();
    expect(screen.queryByText("Sprint review")).toBeNull(); // another day
    fireEvent.keyDown(window, { code: "KeyQ", altKey: true });
    const box = screen.getByRole("searchbox", { name: "Search meetings" });
    expect(document.activeElement).toBe(box);
    fireEvent.change(box, { target: { value: "sprint" } });
    const titles = () => [...document.querySelectorAll(".bc-calendar-meetings strong")].map((e) => e.textContent);
    expect(titles()).toEqual(["Sprint planning", "Sprint review"]);
    expect(screen.getByText(/Meetings matching “sprint”/)).toBeTruthy();
    fireEvent.change(box, { target: { value: "sprint rev" } });
    expect(titles()).toEqual(["Sprint review"]);
    fireEvent.change(box, { target: { value: "retro" } });
    expect(screen.getByText("No meetings match")).toBeTruthy();
    fireEvent.keyDown(box, { key: "Escape" });
    expect(titles()).toEqual(["Budget planning"]);
    vi.useRealTimers();
  });

  it("takes a cancelled meeting off my calendar, from its button or Delete (T-456)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([
      meeting({ id: "gone", title: "Retro", cancelled: true, startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
      meeting({ id: "series", title: "Standup", cancelled: true, occurrenceCancelled: true, recurrence: "FREQ=DAILY", startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T04:15:00Z" }),
    ]);
    renderCalendar();
    const remove = await screen.findByRole("button", { name: "Remove from calendar" });
    expect(screen.getAllByRole("button", { name: "Remove from calendar" })).toHaveLength(1); // not one cancelled occurrence (T-457)
    fireEvent.click(remove);
    await waitFor(() => expect(removeFromCalendar).toHaveBeenCalledWith("gone"));
    removeFromCalendar.mockClear();
    fireEvent.keyDown(remove, { key: "Delete", code: "Delete" });
    await waitFor(() => expect(removeFromCalendar).toHaveBeenCalledWith("gone"));
    vi.useRealTimers();
  });

  it("forwards a meeting I was invited to, from its button or Ctrl+Alt+F (T-458)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([
      meeting({ id: "theirs", title: "Retro", startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
      meeting({ id: "mine", title: "Planning", organizerId: "me", myResponse: null, startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T04:30:00Z" }),
    ]);
    people.mockResolvedValue([{ userId: "binh", displayName: "Binh" }]);
    renderCalendar();
    await openMore("Planning");
    expect(screen.queryByRole("button", { name: "Forward" })).toBeNull(); // not on my own meeting
    await openMore("Retro");
    const button = await screen.findByRole("button", { name: "Forward" });
    // Ctrl+Alt+F on the organiser's own meeting does nothing; on the invited one it opens the form.
    const mine = screen.getByText("Planning").closest("li")!;
    fireEvent.keyDown(mine.querySelector("button")!, { code: "KeyF", key: "f", ctrlKey: true, altKey: true });
    expect(screen.queryByRole("dialog", { name: "Forward meeting" })).toBeNull();
    fireEvent.keyDown(button, { code: "KeyF", key: "f", ctrlKey: true, altKey: true });
    const dialog = await screen.findByRole("dialog", { name: "Forward meeting" });
    const send = within(dialog).getByRole("button", { name: "Send" }) as HTMLButtonElement;
    expect(send.disabled).toBe(true);
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Find people" }), { target: { value: "bi" } });
    fireEvent.click(await within(dialog).findByRole("button", { name: /Binh/ }));
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Message (optional)" }), { target: { value: " Join us " } });
    fireEvent.click(send);
    await waitFor(() => expect(forward).toHaveBeenCalledWith("theirs", ["binh"], "Join us"));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Forward meeting" })).toBeNull());
    fireEvent.click(button);
    fireEvent.keyDown(await screen.findByRole("dialog", { name: "Forward meeting" }), { key: "Escape" });
    expect(screen.queryByRole("dialog", { name: "Forward meeting" })).toBeNull();
    vi.useRealTimers();
  });

  it("replies to a meeting: Alt+R chats with the organiser, Ctrl+Alt+R opens its chat (T-460)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar"]}><Routes>
      <Route path="/calendar" element={<CalendarWorkspace />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
    const join = await screen.findByRole("button", { name: "Join" });
    fireEvent.keyDown(join, { code: "KeyR", key: "r", altKey: true });
    await waitFor(() => expect(chatWith).toHaveBeenCalledWith("boss"));
    expect(await screen.findByText("?c=direct-1")).toBeTruthy();
    cleanup();
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar"]}><Routes>
      <Route path="/calendar" element={<CalendarWorkspace />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
    fireEvent.keyDown(await screen.findByRole("button", { name: "Join" }), { code: "KeyR", key: "r", altKey: true, ctrlKey: true });
    expect(await screen.findByText("?c=chat-m1")).toBeTruthy();
    vi.useRealTimers();
  });

  it("opens the event group chat for the event's organisers and presenters only (T-497)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z", type: 5, eventStaff: true }),
      meeting({ id: "m2", title: "All hands", startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T05:00:00Z", type: 5 })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/calendar"]}><Routes>
      <Route path="/calendar" element={<CalendarWorkspace />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
    const buttons = await screen.findAllByRole("button", { name: "Event group chat" });
    expect(buttons).toHaveLength(1);
    fireEvent.click(buttons[0]!);
    await waitFor(() => expect(eventChat).toHaveBeenCalledWith("m1"));
    expect(await screen.findByText("?c=staff-chat")).toBeTruthy();
    vi.useRealTimers();
  });

  it("copies a meeting's join link (T-348)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" })]);
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    renderCalendar();
    fireEvent.click(await screen.findByRole("button", { name: "Copy link" }));
    expect(await screen.findByText("Meeting link copied")).toBeTruthy();
    expect(joinInfo).toHaveBeenCalledWith("m1");
    expect(writeText).toHaveBeenCalledWith("https://chat.test/meet/123456789012#k=S3cret"); // with its secret (T-1000)
  });

  it("sets how a meeting shows in my availability (T-349)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z", myShowAs: 0 })]);
    setShowAs.mockResolvedValue(meeting({ myShowAs: 3 }));
    renderCalendar();
    await openMore("Sprint review");
    const select = await screen.findByRole("combobox", { name: "Show as" }) as HTMLSelectElement;
    expect(select.value).toBe("0");
    fireEvent.change(select, { target: { value: "3" } });
    await waitFor(() => expect(setShowAs).toHaveBeenCalledWith("m1", 3));
  });

  it("files a meeting under my colour categories and marks its entry (T-727)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z", myCategories: ["green"] })]);
    const { container } = renderCalendar();
    await openMore("Sprint review");
    const group = await screen.findByRole("group", { name: "Category" });
    expect(within(group).getByRole("button", { name: "Green category" }).getAttribute("aria-pressed")).toBe("true");
    expect(container.querySelector('li[data-category="green"]')).toBeTruthy();
    fireEvent.click(within(group).getByRole("button", { name: "Red category" }));
    await waitFor(() => expect(setCategories).toHaveBeenCalledWith("m1", ["green", "red"]));
    fireEvent.click(within(group).getByRole("button", { name: "Green category" }));
    await waitFor(() => expect(setCategories).toHaveBeenCalledWith("m1", []));
  });

  it("shows a month with each day's meetings and picks a day from it", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([
      meeting({ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z" }),
      meeting({ id: "m4", title: "Year end", startAt: "2026-12-30T02:00:00Z", endAt: "2026-12-30T03:00:00Z" }),
    ]);
    renderCalendar();
    await screen.findByText("Sprint review");
    fireEvent.click(screen.getByRole("button", { name: "Month" }));
    const grid = await screen.findByRole("grid");
    await waitFor(() => expect(within(grid).getByText(/Year end/)).toBeTruthy());
    const [from, to] = list.mock.calls[list.mock.calls.length - 1] as [Date, Date];
    expect(to.getTime() - from.getTime()).toBe(35 * 24 * 3600 * 1000); // 30 Nov – 3 Jan, whole weeks
    fireEvent.click(within(grid).getByRole("gridcell", { name: /December 30, 2026/ }));
    expect(await screen.findByRole("region", { name: /December 30, 2026/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Next month" }));
    expect(screen.getByRole("heading", { name: "January 2027" })).toBeTruthy();
    vi.useRealTimers();
  });

  it("shows other people's calendars in the month, each beside mine or all in one (T-1040)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ startAt: "2026-12-10T02:00:00Z", endAt: "2026-12-10T02:30:00Z" })]);
    sharedWithMe.mockResolvedValue([{ userId: "u3", displayName: "Chi", access: "titles" }]);
    sharedEvents.mockResolvedValue([{ startAt: "2026-12-10T01:00:00Z", endAt: "2026-12-10T01:30:00Z", title: "Dentist" },
      { startAt: "2026-12-10T05:00:00Z", endAt: "2026-12-10T05:30:00Z", title: null }]);
    localStorage.setItem("bc.calendar.view", "month");
    localStorage.setItem("bc.calendar.others", JSON.stringify(["u3"]));
    localStorage.removeItem("bc.calendar.split");
    renderCalendar();
    // Split, as calendars start: a month of Chi's own beside mine.
    const hers = await screen.findByRole("grid", { name: "December 2026, Chi" });
    expect(within(hers).getByRole("gridcell", { name: /December 10, 2026, 2 meetings/ }).textContent).toContain("Dentist");
    expect(within(hers).queryByText(/Sprint review/)).toBeNull();
    expect(within(screen.getByRole("grid", { name: "December 2026" })).queryByText(/Dentist/)).toBeNull();
    fireEvent.click(within(hers).getByRole("gridcell", { name: /December 10, 2026/ }));
    expect(await screen.findByRole("region", { name: /December 10, 2026/ })).toBeTruthy();
    // Combined: one month, in time order, hers in her calendar's colour with her name.
    fireEvent.click(screen.getByRole("checkbox", { name: "Split view" }));
    const both = await screen.findByRole("gridcell", { name: /December 10, 2026, 3 meetings/ });
    expect(screen.getAllByRole("grid")).toHaveLength(1);
    expect([...both.querySelectorAll(".bc-calendar-month-item")].map((x) => x.textContent!.replace(/^.*M /, ""))).toEqual(["Dentist", "Sprint review"]);
    expect(within(both).getByTitle("Chi: Dentist").className).toContain("bc-cat-orange");
    for (const key of ["view", "others", "split"]) localStorage.removeItem(`bc.calendar.${key}`);
    sharedWithMe.mockResolvedValue([]);
    vi.useRealTimers();
  });

  it("shows Monday to Friday in the work week and keeps the chosen view (T-361)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([]);
    renderCalendar();
    fireEvent.click(await screen.findByRole("button", { name: "Work week" }));
    const days = within(screen.getByRole("group", { name: "Choose a day" })).getAllByRole("button");
    expect(days).toHaveLength(5);
    expect(days[0]!.getAttribute("aria-label")).toMatch(/^Monday/);
    expect(days[4]!.getAttribute("aria-label")).toMatch(/^Friday/);
    expect(localStorage.getItem("bc.calendar.view")).toBe("workweek");
    // A Sunday chosen in the work week moves on to Monday.
    vi.setSystemTime(new Date("2026-12-06T03:00:00Z"));
    cleanup();
    renderCalendar();
    expect(await screen.findByRole("region", { name: /Monday, December 7, 2026/ })).toBeTruthy();
    cleanup();
    renderCalendar();
    expect(screen.getByRole("button", { name: "Work week" }).getAttribute("aria-pressed")).toBe("true");
    vi.useRealTimers();
  });

  it("has the days I work in the work week (T-361)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-05T03:00:00Z") });
    list.mockResolvedValue([]);
    localStorage.setItem("bc.calendar.view", "workweek");
    renderCalendar();
    // Saturday, before my work days are known.
    expect(await screen.findByRole("region", { name: /Monday, December 7, 2026/ })).toBeTruthy();
    act(() => { keepMyPresence({ workDays: 0b1111100 } as MyPresence); });
    expect(await screen.findByRole("region", { name: /Saturday, December 5, 2026/ })).toBeTruthy();
    const days = within(screen.getByRole("group", { name: "Choose a day" })).getAllByRole("button");
    expect(days.map((day) => day.getAttribute("aria-label")!.split(",")[0])).toEqual(["Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]);
    act(() => { keepMyPresence({ workDays: null } as MyPresence); });
    expect(await screen.findByRole("region", { name: /Monday, December 7, 2026/ })).toBeTruthy();
    vi.useRealTimers();
  });

  it("moves around from the keyboard: views, periods, weeks, months, today and the shortcut list (T-396)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([]);
    localStorage.removeItem("bc.calendar.view");
    renderCalendar();
    await screen.findByRole("button", { name: "Day" });
    const pressed = () => ["Day", "Work week", "Week", "Month"].find((name) => screen.getByRole("button", { name }).getAttribute("aria-pressed") === "true");
    fireEvent.keyDown(window, { code: "Digit1", altKey: true, shiftKey: true });
    expect(pressed()).toBe("Day");
    expect(screen.getByRole("heading", { level: 2, name: /December 2, 2026/ })).toBeTruthy();
    fireEvent.keyDown(window, { code: "ArrowRight", ctrlKey: true, altKey: true });
    expect(screen.getByRole("heading", { level: 2, name: /December 3, 2026/ })).toBeTruthy();
    fireEvent.keyDown(window, { code: "ArrowDown", altKey: true });
    expect(screen.getByRole("heading", { level: 2, name: /December 10, 2026/ })).toBeTruthy();
    fireEvent.keyDown(window, { code: "PageDown", altKey: true });
    expect(screen.getByRole("heading", { level: 2, name: /January 10, 2027/ })).toBeTruthy();
    fireEvent.keyDown(window, { code: "KeyY", altKey: true, shiftKey: true });
    expect(screen.getByRole("heading", { level: 2, name: /December 2, 2026/ })).toBeTruthy();
    // Home too (T-855).
    fireEvent.keyDown(window, { code: "ArrowDown", altKey: true });
    fireEvent.keyDown(window, { key: "Home", code: "Home" });
    expect(screen.getByRole("heading", { level: 2, name: /December 2, 2026/ })).toBeTruthy();
    fireEvent.keyDown(window, { code: "Digit4", ctrlKey: true, altKey: true });
    expect(pressed()).toBe("Month");
    fireEvent.keyDown(window, { code: "Digit2", altKey: true, shiftKey: true });
    expect(pressed()).toBe("Work week");
    // Alt+"-" the week, Alt+"=" the month; Alt+Shift+5 the month with the chosen day's meetings focused (T-459).
    fireEvent.keyDown(window, { code: "Minus", key: "-", altKey: true });
    expect(pressed()).toBe("Week");
    fireEvent.keyDown(window, { code: "Equal", key: "=", altKey: true });
    expect(pressed()).toBe("Month");
    fireEvent.keyDown(window, { code: "Digit1", altKey: true, shiftKey: true });
    fireEvent.keyDown(window, { code: "Digit5", key: "%", altKey: true, shiftKey: true });
    expect(pressed()).toBe("Month");
    await waitFor(() => expect(document.activeElement?.classList.contains("bc-calendar-agenda")).toBe(true));
    fireEvent.keyDown(window, { code: "Digit2", altKey: true, shiftKey: true });
    const print = vi.fn();
    vi.stubGlobal("print", print);
    fireEvent.keyDown(window, { code: "KeyP", key: "p", ctrlKey: true });
    expect(print).toHaveBeenCalledTimes(1); // T-400
    // The Print button opens the print options instead (T-563).
    fireEvent.click(screen.getByRole("button", { name: "Print" }));
    expect(await screen.findByRole("dialog", { name: "Print calendar" })).toBeTruthy();
    expect(print).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    vi.unstubAllGlobals();
    const opened = vi.fn();
    window.addEventListener("bc:open-shortcuts", opened);
    fireEvent.keyDown(window, { key: "?", code: "Slash", shiftKey: true });
    expect(opened).toHaveBeenCalledTimes(1);
    window.removeEventListener("bc:open-shortcuts", opened);
    localStorage.removeItem("bc.calendar.view");
    vi.useRealTimers();
  });

  it("shows a run of two to seven days, from the keyboard or the list (T-398)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([]);
    localStorage.removeItem("bc.calendar.view");
    renderCalendar();
    await screen.findByRole("button", { name: "Day" });
    fireEvent.keyDown(window, { code: "Digit3", altKey: true });
    const strip = () => within(screen.getByRole("group", { name: "Choose a day" })).getAllByRole("button").map((b) => b.getAttribute("aria-label")!.split(",")[0]);
    expect(strip()).toEqual(["Wednesday", "Thursday", "Friday"]);
    expect((screen.getByLabelText("Number of days") as HTMLSelectElement).value).toBe("3");
    fireEvent.click(screen.getByRole("button", { name: "Next 3 days" }));
    expect(strip()).toEqual(["Saturday", "Sunday", "Monday"]);
    await waitFor(() => expect(list).toHaveBeenLastCalledWith(expect.any(Date), expect.any(Date)));
    const [from, to] = list.mock.lastCall as [Date, Date];
    expect((to.getTime() - from.getTime()) / 86_400_000).toBe(3);
    fireEvent.change(screen.getByLabelText("Number of days"), { target: { value: "5" } });
    expect(strip()).toHaveLength(5);
    fireEvent.keyDown(window, { code: "Digit1", altKey: true });
    expect(screen.getByRole("button", { name: "Day" }).getAttribute("aria-pressed")).toBe("true");
    localStorage.removeItem("bc.calendar.view");
    localStorage.removeItem("bc.calendar.days");
    vi.useRealTimers();
  });

  it("shows one day at a time in the day view, a day per arrow (T-361)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([]);
    renderCalendar();
    fireEvent.click(await screen.findByRole("button", { name: "Day" }));
    expect(screen.queryByRole("group", { name: "Choose a day" })).toBeNull();
    expect(screen.getByRole("heading", { level: 2, name: /December 2, 2026/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Next day" }));
    expect(screen.getByRole("heading", { level: 2, name: /December 3, 2026/ })).toBeTruthy();
    vi.useRealTimers();
  });

  it("says when the meetings could not be loaded and tries again", async () => {
    list.mockRejectedValueOnce(new Error("down")).mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter><CalendarWorkspace /></MemoryRouter></QueryClientProvider>);
    expect((await screen.findByRole("alert")).textContent).toContain("Your meetings couldn't be loaded.");
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
  });

  it("tells what a meeting is about, who organises it and who comes (T-961)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ organizerId: "lan", organizerName: "Lan", startAt: "2026-12-02T07:00:00Z", endAt: "2026-12-02T08:00:00Z",
      descriptionHtml: "<p>Agenda</p><p>Bring <b>demos</b><img src=x onerror=alert(1)></p>",
      invitees: [{ userId: "me", email: null, displayName: "Me", required: true, response: 1 }, { userId: null, email: "guest@example.com", displayName: null, required: false, response: 0 }] })]);
    renderCalendar();
    const summary = (await screen.findByText("View details")).closest("summary")!;
    expect(summary.textContent).toBe("View detailsAgenda Bring demos");
    const details = summary.parentElement!;
    expect(within(details).getByText("Organised by Lan")).toBeTruthy();
    expect(details.querySelector(".bc-meeting-details-text b")?.textContent).toBe("demos");
    expect(details.querySelector("[onerror]")).toBeNull();
    // Each with their picture, here initials (T-970).
    expect(within(details).getAllByRole("listitem", { hidden: true }).map((li) => li.textContent)).toEqual(["MMe Accepted", "Gguest@example.com Not answered · Optional"]);
    vi.useRealTimers();
  });

  it("lets the organiser edit or cancel an occurrence and all after it (T-1009)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    const row = meeting({ organizerId: "me", recurrence: "FREQ=WEEKLY;BYDAY=WE;COUNT=6", startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z",
      occurrenceStart: "2026-12-02T02:00:00Z" });
    list.mockResolvedValue([row]);
    following.mockResolvedValue({ ...row, occurrenceStart: null, recurrence: "FREQ=WEEKLY;BYDAY=WE;COUNT=4" });
    const confirmed = vi.fn(() => false);
    vi.stubGlobal("confirm", confirmed);
    renderCalendar();
    await openMore("Sprint review");
    fireEvent.click(await screen.findByRole("button", { name: "Cancel this and all following" }));
    expect(confirmed).toHaveBeenCalledTimes(1);
    expect(cancelFollowing).not.toHaveBeenCalled();
    confirmed.mockReturnValue(true);
    fireEvent.click(screen.getByRole("button", { name: "Cancel this and all following" }));
    await waitFor(() => expect(cancelFollowing).toHaveBeenCalledWith("m1", "2026-12-02T02:00:00Z"));

    fireEvent.click(screen.getByRole("button", { name: "Edit this and all following" }));
    const form = await screen.findByRole("dialog", { name: "Edit this and all following" });
    expect(following).toHaveBeenCalledWith("m1", "2026-12-02T02:00:00Z");
    expect(within(form).getByText(/Earlier occurrences stay as they are/)).toBeTruthy();
    fireEvent.change(within(form).getByLabelText("Title"), { target: { value: "Sprint review, new team" } });
    update.mockClear();
    fireEvent.click(within(form).getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(changeFollowing).toHaveBeenCalledWith("m1", "2026-12-02T02:00:00Z",
      expect.objectContaining({ title: "Sprint review, new team", startAt: "2026-12-02T02:00:00.000Z", recurrence: "FREQ=WEEKLY;BYDAY=WE;COUNT=4" })));
    expect(update).not.toHaveBeenCalled();
    vi.useRealTimers();
  });

  it("lets the organiser edit or cancel one occurrence of a recurring meeting", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ organizerId: "me", recurrence: "FREQ=WEEKLY;BYDAY=WE", startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T02:30:00Z",
      occurrenceStart: "2026-12-02T02:00:00Z" })]);
    vi.stubGlobal("confirm", () => true);
    renderCalendar();
    await openMore("Sprint review");
    fireEvent.click(await screen.findByRole("button", { name: "Cancel this occurrence" }));
    await waitFor(() => expect(cancelOccurrence).toHaveBeenCalledWith("m1", "2026-12-02T02:00:00Z"));

    // Its own time, title and details (T-960); those invited are the series', and none are added here.
    fireEvent.click(screen.getByRole("button", { name: "Edit this occurrence" }));
    const form = screen.getByRole("dialog", { name: "Edit this occurrence" });
    expect((within(form).getByLabelText("Date") as HTMLInputElement).value).toBe("2026-12-02");
    expect((within(form).getByLabelText("Start") as HTMLInputElement).value).toBe("09:00");
    fireEvent.change(within(form).getByLabelText("Title"), { target: { value: "Sprint review: demo day" } });
    fireEvent.change(within(form).getByLabelText("Details"), { target: { value: "Bring your demos" } });
    fireEvent.change(within(form).getByLabelText("Date"), { target: { value: "2026-12-03" } });
    fireEvent.change(within(form).getByLabelText("Start"), { target: { value: "14:15" } });
    fireEvent.click(within(form).getByRole("button", { name: "Send update" }));
    // 14:15 in Hanoi, the same length.
    await waitFor(() => expect(editOccurrence).toHaveBeenCalledWith("m1", "2026-12-02T02:00:00Z", { title: "Sprint review: demo day", descriptionHtml: "<p>Bring your demos</p>",
      startAt: "2026-12-03T07:15:00.000Z", endAt: "2026-12-03T07:45:00.000Z" }));
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it("lets the organiser choose specific presenters among the invitees and save the options", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([meeting({ organizerId: "me", startAt: "2026-12-02T07:00:00Z", endAt: "2026-12-02T08:00:00Z",
      invitees: [{ userId: "u-an", email: null, displayName: "An", required: true, response: 1 }] })]);
    options.mockResolvedValue({ lobbyBypass: "Organization", presenters: "Everyone", presenterIds: [], attendeeMic: true, attendeeCamera: true, chat: "On",
      reactions: true, recordAutomatically: false, locked: false, hideAttendeeNames: false, allowForwarding: true, qaModerated: false, coOrganizerIds: [] });
    renderCalendar();
    await openMore("Sprint review");
    fireEvent.click(await screen.findByRole("button", { name: "Meeting options" }));
    fireEvent.change(await screen.findByLabelText("Who can present?"), { target: { value: "Specific" } });
    fireEvent.click(within(screen.getByRole("list", { name: "Who can present?" })).getByLabelText("An"));
    fireEvent.click(within(screen.getByRole("group", { name: /Co-organisers/ })).getByLabelText("An"));
    fireEvent.click(screen.getByLabelText("Allow mic for attendees"));
    // T-368–T-372: who admits, nobody waiting, who records, who watches the recordings (specific people), the attendance report.
    fireEvent.change(screen.getByLabelText("Who can admit from the lobby?"), { target: { value: "Organizers" } });
    fireEvent.click(screen.getByLabelText("Reject anyone who can't bypass the lobby"));
    fireEvent.change(screen.getByLabelText("Who can record?"), { target: { value: "NoOne" } });
    fireEvent.change(screen.getByLabelText("Who can watch the recordings?"), { target: { value: "Specific" } });
    fireEvent.click(within(screen.getByRole("list", { name: "Who can watch the recordings?" })).getByLabelText("An"));
    fireEvent.click(screen.getByLabelText("Allow attendance report"));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(setOptions).toHaveBeenCalled());
    expect(setOptions.mock.calls[0]![1]).toMatchObject({ presenters: "Specific", presenterIds: ["u-an"], attendeeMic: false, coOrganizerIds: ["u-an"],
      lobbyAdmitters: "Organizers", rejectLobby: true, recorders: "NoOne", recordingAccess: "Specific", recordingViewerIds: ["u-an"], attendanceReport: false });
    vi.useRealTimers();
  });

  it("sends the new meeting with Ctrl+Enter and discards it with Esc, asking when something was typed (T-397)", async () => {
    list.mockResolvedValue([]);
    create.mockReset();
    create.mockResolvedValue({ meeting: meeting({ organizerId: "me", joinCode: "987654321012" }), passcode: "Ab3dEf" });
    renderCalendar();
    const open = async () => fireEvent.click(await screen.findByRole("button", { name: /New meeting/ }));
    await open();
    fireEvent.keyDown(window, { key: "Escape", code: "Escape" });
    expect(screen.queryByRole("dialog", { name: "New meeting" })).toBeNull();
    await open();
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Weekly" } });
    const confirm = vi.fn(() => false);
    vi.stubGlobal("confirm", confirm);
    fireEvent.keyDown(window, { key: "Escape", code: "Escape" });
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("dialog", { name: "New meeting" })).toBeTruthy();
    vi.unstubAllGlobals();
    fireEvent.keyDown(window, { key: "Enter", code: "Enter", ctrlKey: true });
    await screen.findByText("Ab3dEf");
    expect(create).toHaveBeenCalledTimes(1);
    create.mockReset();
  });

  it("sends the new meeting with Ctrl+S once it has a title, and only once (T-394)", async () => {
    list.mockResolvedValue([]);
    create.mockReset();
    create.mockResolvedValue({ meeting: meeting({ organizerId: "me", joinCode: "987654321012" }), passcode: "Ab3dEf" });
    renderCalendar();
    fireEvent.click(await screen.findByRole("button", { name: /New meeting/ }));
    fireEvent.keyDown(window, { code: "KeyS", ctrlKey: true });
    expect(create).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Weekly" } });
    fireEvent.keyDown(window, { code: "KeyS", ctrlKey: true });
    fireEvent.keyDown(window, { code: "KeyS", ctrlKey: true });
    await screen.findByText("Ab3dEf");
    expect(create).toHaveBeenCalledTimes(1);
    expect((create.mock.calls[0]![0] as { title: string }).title).toBe("Weekly");
    create.mockReset();
  });

  it("schedules a meeting at the chosen wall-clock time in the person's zone and shows its code and passcode", async () => {
    list.mockResolvedValue([]);
    create.mockResolvedValue({ meeting: meeting({ organizerId: "me", joinCode: "987654321012" }), passcode: "Ab3dEf", link: "https://chat.test/meet/987654321012#k=S3cret" });
    renderCalendar();
    fireEvent.click(await screen.findByRole("button", { name: /New meeting/ }));
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: " Kick-off " } });
    fireEvent.change(screen.getByLabelText("Date"), { target: { value: "2026-12-10" } });
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "14:30" } });
    fireEvent.change(screen.getByLabelText("Repeat"), { target: { value: "weekly" } });
    fireEvent.change(screen.getByLabelText("People"), { target: { value: "guest@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Invite guest@example.com" }));
    // Private channels are not offered (they cannot hold meetings).
    const channels = await screen.findByLabelText("Add channel");
    await waitFor(() => expect(screen.getByRole("option", { name: "Ops › General" })).toBeTruthy());
    expect(screen.queryByRole("option", { name: "Ops › Secret" })).toBeNull();
    fireEvent.change(channels, { target: { value: "t1/c1" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    const input = create.mock.calls[0]![0] as { title: string; startAt: string; endAt: string; timeZone: string; invitees: unknown[] };
    expect(input.title).toBe("Kick-off");
    expect(input.startAt).toBe("2026-12-10T07:30:00.000Z");
    expect(input.endAt).toBe("2026-12-10T08:00:00.000Z");
    expect(input.timeZone).toBe("Asia/Ho_Chi_Minh");
    expect((input as unknown as { recurrence: string }).recurrence).toBe("FREQ=WEEKLY;BYDAY=TH;COUNT=10"); // 10 Dec 2026 is a Thursday
    expect(input.invitees).toEqual([{ email: "guest@example.com", required: true }]);
    expect(input).toMatchObject({ teamId: "t1", channelId: "c1" });
    expect(await screen.findByText("Ab3dEf")).toBeTruthy();
    expect(screen.getByText("987 654 321 012")).toBeTruthy();
  });
});

describe("the organisation's holidays (T-857)", () => {
  it("labels holidays on their days, every year for a yearly one, and the navigation pane turns the calendar off", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-02T03:00:00Z") });
    list.mockResolvedValue([]);
    holidays.mockResolvedValue([{ id: "h1", name: "New Year", date: "2020-01-01", yearly: true },
      { id: "h2", name: "Company day", date: "2026-12-24", yearly: false }, { id: "h3", name: "Old day", date: "2025-12-25", yearly: false }]);
    localStorage.setItem("bc.calendar.view", "month");
    localStorage.setItem("bc.calendar.navPane", "1");
    localStorage.removeItem("bc.calendar.holidays");
    renderCalendar();
    expect(await screen.findByRole("gridcell", { name: /December 24, 2026.*Company day/ })).toBeTruthy();
    expect(screen.queryByText("Old day")).toBeNull();
    fireEvent.keyDown(window, { code: "PageDown", altKey: true });
    expect(await screen.findByRole("gridcell", { name: /January 1, 2027.*New Year/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "Holidays" }));
    expect(screen.queryByText("New Year")).toBeNull();
    expect(localStorage.getItem("bc.calendar.holidays")).toBe("0");
    localStorage.removeItem("bc.calendar.navPane");
    localStorage.removeItem("bc.calendar.holidays");
    vi.useRealTimers();
  });
});

