import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";
import { ApiError } from "../../api/errors";
import "../../i18n";

const bookableRooms = vi.fn();
const create = vi.fn();
const setRoom = vi.fn();
const setCategories = vi.fn();
const update = vi.fn();
const notes = vi.hoisted(() => vi.fn());
const notePeople = vi.hoisted(() => vi.fn());
// The editor itself has its own tests: here a plain box that hands on what is written and who can be named.
vi.mock("../chat/RichEditor", () => ({ RichEditor: ({ label, initialHtml, onChange, mentionItems }: { label: string; initialHtml: string; onChange: (html: string) => void;
  mentionItems: { label: string }[] }) => <textarea aria-label={label} defaultValue={initialHtml} data-people={mentionItems.map((p) => p.label).join()} onChange={(e) => onChange(e.target.value)} /> }));
vi.mock("../../api/meetings", () => ({
  MEETING_CATEGORIES: ["red", "orange", "yellow", "green", "blue", "purple"],
  meetingsApi: {
    notes: (id: string) => notes(id), notePeople: (id: string) => notePeople(id),
    setCategories: (id: string, c: string[]) => setCategories(id, c), update: (id: string, body: unknown) => update(id, body),
    bookableRooms: (from?: string, to?: string) => bookableRooms(from, to), create: (body: unknown) => create(body),
    setRoom: (id: string, room: string | null) => setRoom(id, room), availability: vi.fn().mockResolvedValue([]),
  },
}));
const templates = vi.hoisted(() => vi.fn());
vi.mock("../../api/meetingTemplates", () => ({ meetingTemplatesApi: { list: () => templates() } }));
const labels = vi.hoisted(() => vi.fn());
vi.mock("../../api/meetingLabels", () => ({ meetingLabelsApi: { list: () => labels() } }));
const teamList = vi.hoisted(() => ({ value: [] as unknown[] }));
vi.mock("../../api/client", () => ({ api: { people: vi.fn().mockResolvedValue([]), teams: () => Promise.resolve(teamList.value) } }));
const createFor = vi.hoisted(() => vi.fn());
vi.mock("../../api/calendars", () => ({ calendarsApi: { createMeeting: (owner: string, body: unknown) => createFor(owner, body) } }));
const session = vi.hoisted(() => ({ me: { userId: "me" } as Record<string, unknown>, settings: {} }));
vi.mock("../../store/session", () => ({ useSession: (select: (s: unknown) => unknown) => select(session) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
beforeEach(() => { templates.mockResolvedValue([]); labels.mockResolvedValue([]); session.me = { userId: "me" }; teamList.value = []; });

const { NewMeetingDialog } = await import("./NewMeetingDialog");
const { meetingsApi } = await import("../../api/meetings");

const meeting = { id: "m1", title: "Plan", joinCode: "123456789012", roomName: null };

describe("booking a room when scheduling (T-511)", () => {
  it("shows whether each room is free, keeps a busy one out of reach and books the chosen one", async () => {
    bookableRooms.mockResolvedValue([
      { id: "lotus", name: "Lotus", building: "Tower A", capacity: 8, available: true },
      { id: "orchid", name: "Orchid", building: null, capacity: null, available: false },
    ]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    setRoom.mockResolvedValue({ ...meeting, roomName: "Lotus" });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
    </QueryClientProvider>);
    const lotus = await screen.findByRole("option", { name: /Lotus · Tower A · 8 seats — available/ });
    const orchid = screen.getByRole<HTMLOptionElement>("option", { name: /Orchid — busy/ });
    expect(orchid.disabled).toBe(true);
    // The rooms are asked for the chosen time: 09:00 for 30 minutes.
    expect(bookableRooms).toHaveBeenCalledWith("2027-03-01T09:00:00.000Z", "2027-03-01T09:30:00.000Z");

    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.change(lotus.closest("select")!, { target: { value: "lotus" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(setRoom).toHaveBeenCalledWith("m1", "lotus"));
    expect(await screen.findByText("Lotus")).toBeTruthy();
  });

  it("narrows the rooms by building and seats (T-513)", async () => {
    bookableRooms.mockResolvedValue([
      { id: "lotus", name: "Lotus", building: "Tower A", capacity: 8, available: true },
      { id: "orchid", name: "Orchid", building: "Tower B", capacity: 4, available: true },
      { id: "iris", name: "Iris", building: "Tower A", capacity: 20, available: true },
    ]);
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
    </QueryClientProvider>);
    await screen.findByRole("option", { name: /Orchid/ });
    fireEvent.change(screen.getByLabelText("Building"), { target: { value: "Tower A" } });
    expect(screen.queryByRole("option", { name: /Orchid/ })).toBeNull();
    fireEvent.change(screen.getByLabelText("Seats at least"), { target: { value: "10" } });
    expect(screen.queryByRole("option", { name: /Lotus/ })).toBeNull();
    expect(screen.getByRole("option", { name: /Iris/ })).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Seats at least"), { target: { value: "50" } });
    expect(screen.getByRole("option", { name: "No room fits: change the filters" })).toBeTruthy();
  });
});

describe("scheduling with a meeting template (T-608)", () => {
  it("offers the organisation's templates and sends the chosen one", async () => {
    bookableRooms.mockResolvedValue([]);
    templates.mockResolvedValue([{ id: "t1", name: "Client call", description: "Guests wait", values: {}, locked: [], hidden: [] }]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
    </QueryClientProvider>);
    await screen.findByRole("option", { name: "Client call" });
    fireEvent.change(screen.getByLabelText("Template"), { target: { value: "t1" } });
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ title: "Plan", templateId: "t1" })));
  });
});

describe("categorising a new meeting (T-727)", () => {
  it("files the new meeting under the chosen categories", async () => {
    bookableRooms.mockResolvedValue([]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    setCategories.mockResolvedValue({ ...meeting, myCategories: ["blue"] });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
    </QueryClientProvider>);
    fireEvent.click(screen.getByRole("button", { name: "Blue category" }));
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(setCategories).toHaveBeenCalledWith("m1", ["blue"]));
  });
});

describe("scheduling with a sensitivity label (T-610)", () => {
  const open = () => render(<QueryClientProvider client={new QueryClient()}>
    <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
  </QueryClientProvider>);

  it("asks for a label when the policy requires one, and sends the chosen one", async () => {
    bookableRooms.mockResolvedValue([]);
    labels.mockResolvedValue([{ id: "l1", name: "Internal", description: null, default: false, settings: {} }]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    session.me = { userId: "me", requireMeetingLabel: true };
    open();
    await screen.findByRole("option", { name: "Internal" });
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    expect(screen.getByText("Your organization requires a sensitivity label on meetings.")).toBeTruthy();
    expect((screen.getByRole("button", { name: "Send" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Sensitivity"), { target: { value: "l1" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ labelId: "l1" })));
  });

  it("lets the organisation's default label stand for a required one", async () => {
    bookableRooms.mockResolvedValue([]);
    labels.mockResolvedValue([{ id: "l1", name: "Internal", description: null, default: true, settings: {} }]);
    session.me = { userId: "me", requireMeetingLabel: true };
    open();
    await screen.findByRole("option", { name: "Internal" });
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    expect((screen.getByRole("button", { name: "Send" }) as HTMLButtonElement).disabled).toBe(false);
  });

  it("duplicates a meeting: its title, time, length, details and invitees, sent as a new meeting (T-795)", async () => {
    bookableRooms.mockResolvedValue([]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    const source = { id: "old", title: "Weekly sync", descriptionHtml: "<p>Agenda &amp; notes</p>", startAt: "2027-03-04T14:15:00Z", endAt: "2027-03-04T15:00:00Z",
      timeZone: "UTC", recurrence: null, type: 0, organizerId: "me", conversationId: "c-old", joinCode: "111111111111",
      invitees: [{ userId: "ann", email: null, displayName: "Ann", required: true, response: 1 }, { userId: null, email: "guest@example.com", displayName: null, required: false, response: 0 }] };
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" from={source as never} onClose={() => undefined} onCreated={() => undefined} />
    </QueryClientProvider>);
    expect((screen.getByLabelText("Title") as HTMLInputElement).value).toBe("Weekly sync");
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    expect(create).toHaveBeenCalledWith(expect.objectContaining({
      title: "Weekly sync", descriptionHtml: "<p>Agenda &amp; notes</p>", startAt: "2027-03-04T14:15:00.000Z", endAt: "2027-03-04T15:00:00.000Z",
      invitees: [{ userId: "ann", required: true }, { email: "guest@example.com", required: false }],
    }));
  });

  it("edits my meeting: the new time with the same details, sent as an update, without the scheduling-only choices (T-796)", async () => {
    bookableRooms.mockResolvedValue([]);
    templates.mockResolvedValue([{ id: "t1", name: "Town", values: {}, locked: [] }]);
    const source = { id: "m9", title: "Review", descriptionHtml: "<p><b>Agenda</b></p>", startAt: "2027-03-04T10:00:00Z", endAt: "2027-03-04T11:00:00Z",
      timeZone: "UTC", recurrence: null, type: 0, organizerId: "me", invitees: [{ userId: "ann", email: null, displayName: "Ann", required: true, response: 1 }] };
    update.mockResolvedValue({ ...source, startAt: "2027-03-04T13:30:00Z" });
    const onCreated = vi.fn();
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" edit={source as never} onClose={onClose} onCreated={onCreated} />
    </QueryClientProvider>);
    expect(screen.getByRole("dialog", { name: "Edit meeting" })).toBeTruthy();
    expect(screen.queryByLabelText("Repeat")).toBeNull();
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "13:30" } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(update).toHaveBeenCalled());
    expect(update).toHaveBeenCalledWith("m9", { title: "Review", descriptionHtml: "<p><b>Agenda</b></p>", startAt: "2027-03-04T13:30:00.000Z",
      endAt: "2027-03-04T14:30:00.000Z", timeZone: "UTC", recurrence: null, invitees: [{ userId: "ann", required: true }] });
    expect(create).not.toHaveBeenCalled();
    expect(onCreated).toHaveBeenCalled();
    expect(onClose).toHaveBeenCalled();
  });

  it("edits a whole series: the pattern stays unless another is chosen (T-946)", async () => {
    bookableRooms.mockResolvedValue([]);
    update.mockReset();
    const source = { id: "s1", title: "Stand-up", descriptionHtml: null, startAt: "2027-03-01T10:00:00Z", endAt: "2027-03-01T10:15:00Z",
      timeZone: "UTC", recurrence: "FREQ=WEEKLY;BYDAY=MO;COUNT=8", type: 0, organizerId: "me", invitees: [] };
    update.mockResolvedValue(source);
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-15T00:00:00Z")} timeZone="UTC" edit={source as never} onClose={vi.fn()} onCreated={vi.fn()} />
    </QueryClientProvider>);
    expect(screen.getByRole("dialog", { name: "Edit series" })).toBeTruthy();
    expect((screen.getByLabelText("Series starts") as HTMLInputElement).disabled).toBe(true);
    expect(screen.getByRole("option", { name: "As it is now: Every week on Monday, 8 times" })).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "11:00" } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(update).toHaveBeenLastCalledWith("s1", expect.objectContaining({ startAt: "2027-03-01T11:00:00.000Z", recurrence: "FREQ=WEEKLY;BYDAY=MO;COUNT=8" })));
    fireEvent.change(screen.getByLabelText("Repeat"), { target: { value: "weekdays" } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(update).toHaveBeenLastCalledWith("s1", expect.objectContaining({ recurrence: "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=10" })));
  });
});

describe("a channel meeting for someone whose calendar I schedule on (T-833)", () => {
  it("offers my channels, a meeting outside channels too, and sends the channel with the owner's meeting", async () => {
    teamList.value = [{ id: "t1", name: "Sales", archived: false, channels: [{ id: "c1", name: "General", type: 0 }, { id: "c2", name: "Board", type: 1 }] }];
    createFor.mockResolvedValue({ meeting, passcode: "abc123" });
    render(<QueryClientProvider client={new QueryClient()}><NewMeetingDialog day={new Date(2026, 11, 22)} timeZone="UTC" onClose={vi.fn()}
      onCreated={vi.fn()} owner={{ userId: "boss", name: "Boss" }} /></QueryClientProvider>);
    const select = await screen.findByLabelText("Add channel") as HTMLSelectElement;
    await waitFor(() => expect(select.options.length).toBe(2));
    expect([...select.options].map((o) => o.textContent)).toEqual([expect.any(String), "Sales › General"]);
    fireEvent.change(select, { target: { value: "t1/c1" } });
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(createFor).toHaveBeenCalledWith("boss", expect.objectContaining({ teamId: "t1", channelId: "c1" })));
  });
});

describe("how a meeting repeats (T-979)", () => {
  const open = (props: object = {}) => {
    bookableRooms.mockResolvedValue([]);
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="Asia/Ho_Chi_Minh" onClose={() => undefined} onCreated={() => undefined} {...props} />
    </QueryClientProvider>);
    if (!("edit" in props)) fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
  };
  const repeat = (value: string) => fireEvent.change(screen.getByLabelText("Repeat"), { target: { value } });
  const send = (name = "Send") => fireEvent.click(screen.getByRole("button", { name }));

  it("offers daily and yearly, without an end when chosen", async () => {
    open();
    expect([...(screen.getByLabelText("Repeat") as HTMLSelectElement).options].map((o) => o.textContent)).toEqual(
      ["Does not repeat", "Daily", "Every weekday", "Weekly", "Every two weeks", "Monthly", "Yearly", "Custom…"]);
    repeat("yearly");
    expect(screen.getByText("Every year on March 1, 10 times.")).toBeTruthy();
    fireEvent.click(screen.getByRole("radio", { name: "Never" }));
    expect(screen.getByText("Every year on March 1.")).toBeTruthy();
    send();
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ recurrence: "FREQ=YEARLY", startAt: "2027-03-01T02:00:00.000Z" })));
  });

  it("repeats every few weeks on the chosen days until a day; the first meeting is on the first of those days", async () => {
    open();
    repeat("custom");
    fireEvent.change(screen.getByLabelText("How many"), { target: { value: "2" } });
    expect(screen.getByRole("button", { name: "Monday" }).getAttribute("aria-pressed")).toBe("true"); // 1 March 2027
    fireEvent.click(screen.getByRole("button", { name: "Monday" })); // the only day stays
    expect(screen.getByRole("button", { name: "Monday" }).getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(screen.getByRole("button", { name: "Thursday" }));
    fireEvent.click(screen.getByRole("button", { name: "Tuesday" }));
    fireEvent.click(screen.getByRole("button", { name: "Monday" }));
    fireEvent.click(screen.getByRole("radio", { name: /^On/ }));
    expect((screen.getByLabelText("Last day") as HTMLInputElement).value).toBe("2027-03-02");
    fireEvent.change(screen.getByLabelText("Last day"), { target: { value: "2027-03-01" } });
    expect(screen.getByRole("alert").textContent).toBe("The last day is before the first meeting.");
    expect((screen.getByRole("button", { name: "Send" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Last day"), { target: { value: "2027-04-30" } });
    expect(screen.getByText("Every 2 weeks on Tuesday and Thursday, until Apr 30, 2027. The first meeting is on Tuesday, March 2.")).toBeTruthy();
    send();
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({
      recurrence: "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,TH;UNTIL=20270430T165900Z", startAt: "2027-03-02T02:00:00.000Z" })));
  });

  it("says which months or years are left out, and lets a number be typed anew", () => {
    open({ day: new Date("2027-03-31T00:00:00Z") });
    repeat("custom");
    fireEvent.change(screen.getByLabelText("Unit"), { target: { value: "MONTHLY" } });
    const every = screen.getByLabelText("How many") as HTMLInputElement;
    fireEvent.change(every, { target: { value: "" } });
    expect(every.value).toBe("");
    fireEvent.change(every, { target: { value: "3" } });
    expect(screen.getByText("Every 3 months on day 31, 10 times. Months without day 31 are left out.")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Date"), { target: { value: "2028-02-29" } });
    repeat("yearly");
    expect(screen.getByText(/29 February comes only in leap years/)).toBeTruthy();
  });

  it("keeps any rule a series has and says it; a custom repeat starts from it", async () => {
    update.mockReset();
    const series = { id: "s1", title: "Board", descriptionHtml: null, startAt: "2027-01-12T02:00:00Z", endAt: "2027-01-12T03:00:00Z",
      timeZone: "Asia/Ho_Chi_Minh", recurrence: "FREQ=MONTHLY;INTERVAL=3;BYDAY=2TU;UNTIL=20281231T165900Z", type: 0, organizerId: "me", invitees: [] };
    update.mockResolvedValue(series);
    open({ edit: series });
    expect(screen.getByRole("option", { name: "As it is now: Every 3 months on the second Tuesday, until Dec 31, 2028" })).toBeTruthy();
    send("Send update");
    await waitFor(() => expect(update).toHaveBeenLastCalledWith("s1", expect.objectContaining({ recurrence: series.recurrence })));
    repeat("custom");
    expect((screen.getByLabelText("How many") as HTMLInputElement).value).toBe("3");
    expect((screen.getByLabelText("Unit") as HTMLSelectElement).value).toBe("MONTHLY");
    expect((screen.getByLabelText("Last day") as HTMLInputElement).value).toBe("2028-12-31");
  });
});

describe("the attendees' local time (T-983)", () => {
  it("shows the chosen time for the people invited, not for me, and says that a zone is unknown for someone outside", async () => {
    vi.mocked(meetingsApi.availability).mockResolvedValue([{ userId: "me", busy: [], timeZone: "Asia/Tokyo" }, { userId: "an", busy: [], timeZone: "Europe/Paris" }]);
    const from = { ...meeting, startAt: "2027-03-01T02:00:00Z", endAt: "2027-03-01T02:30:00Z", descriptionHtml: null, recurrence: null,
      invitees: [{ userId: "an", email: null, displayName: "An", required: true }, { userId: null, email: "guest@partner.test", displayName: null, required: true }] };
    render(<QueryClientProvider client={new QueryClient()}><NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="Asia/Ho_Chi_Minh"
      from={from as unknown as Meeting} onClose={vi.fn()} onCreated={vi.fn()} /></QueryClientProvider>);
    const list = await screen.findByRole("list", { name: "Local time for attendees" });
    await waitFor(() => expect(list.textContent).toBe("An: 03:00 AM–03:30 AM Night Europe/Paris (GMT+1)Time zone unknown: guest@partner.test"));
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "15:00" } });
    expect(list.textContent).toContain("An: 09:00 AM–09:30 AM Europe/Paris");
  });
});

describe("the agenda in the scheduling form (T-991)", () => {
  const existing = { id: "m1", title: "Plan", descriptionHtml: null, startAt: "2027-03-01T09:00:00Z", endAt: "2027-03-01T09:30:00Z", timeZone: "UTC", recurrence: null,
    invitees: [{ userId: "an", email: null, displayName: "An", required: true, response: 0 }], joinCode: "123456789012" } as unknown as Meeting;
  const show = (props: Partial<Parameters<typeof NewMeetingDialog>[0]> = {}) => {
    bookableRooms.mockResolvedValue([]);
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewMeetingDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={onClose} onCreated={() => undefined} {...props} />
    </QueryClientProvider>);
    return onClose;
  };
  const box = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Agenda" });

  it("goes with the new meeting in one request, for one's own calendar and for someone else's", async () => {
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    createFor.mockResolvedValue({ meeting, passcode: "abc123" });
    show();
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Add an agenda" }));
    fireEvent.change(box(), { target: { value: "<p>Numbers</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalledWith(expect.objectContaining({ title: "Plan", agendaHtml: "<p>Numbers</p>" })));
    cleanup();

    show({ owner: { userId: "boss", name: "Boss" } });
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Add an agenda" }));
    expect(box().dataset.people).toBe("Boss");
    fireEvent.change(box(), { target: { value: "<p>Theirs</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(createFor).toHaveBeenCalledWith("boss", expect.objectContaining({ agendaHtml: "<p>Theirs</p>" })));
  });

  it("sends none when none was written, and asks before throwing one away; nothing is saved then", async () => {
    create.mockResolvedValue({ meeting, passcode: "abc123" });
    const onClose = show();
    fireEvent.click(screen.getByRole("button", { name: "Add an agenda" }));
    fireEvent.change(box(), { target: { value: "<p>Draft</p>" } });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(onClose).not.toHaveBeenCalled();
    confirm.mockReturnValue(true);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(onClose).toHaveBeenCalled();
    expect(create).not.toHaveBeenCalled();
    confirm.mockRestore();

    fireEvent.click(screen.getByRole("button", { name: "Remove the agenda" }));
    fireEvent.change(screen.getByLabelText("Title"), { target: { value: "Plan" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(create).toHaveBeenCalled());
    expect(create.mock.calls[0]![0]).not.toHaveProperty("agendaHtml");
  });

  it("leaves Esc to a list open in the editor", () => {
    const onClose = show();
    fireEvent.click(screen.getByRole("button", { name: "Add an agenda" }));
    box().addEventListener("keydown", (event) => event.preventDefault());
    fireEvent.keyDown(box(), { key: "Escape", bubbles: true, cancelable: true });
    expect(onClose).not.toHaveBeenCalled();
  });

  it("changes an existing agenda from the version it was written from, and leaves it alone when untouched", async () => {
    notes.mockResolvedValue({ html: "<p>Old</p>", text: "Old", version: 3 });
    notePeople.mockResolvedValue([{ userId: "an", displayName: "An" }]);
    update.mockResolvedValue(existing);
    show({ edit: existing });
    fireEvent.click(screen.getByRole("button", { name: "Change the agenda" }));
    await waitFor(() => expect(box().value).toBe("<p>Old</p>"));
    expect(box().dataset.people).toBe("An");
    fireEvent.change(box(), { target: { value: "<p>New</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(update).toHaveBeenCalledWith("m1", expect.objectContaining({ agendaHtml: "<p>New</p>", agendaVersion: 3 })));
    cleanup();
    update.mockClear();
    show({ edit: existing });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(update).toHaveBeenCalled());
    expect(update.mock.calls[0]![1]).not.toHaveProperty("agendaHtml");
  });

  it("takes along ticks made meanwhile, and on any other change keeps the text and offers the latest", async () => {
    const item = (done: boolean) => `<ul data-type="taskList"><li data-type="taskItem" data-checked="${done}" data-id="i1"><p>One</p></li></ul>`;
    notes.mockResolvedValueOnce({ html: item(false), text: "", version: 1 }).mockResolvedValueOnce({ html: item(true), text: "", version: 2 });
    notePeople.mockResolvedValue([]);
    const changed = new ApiError(409, "note_changed", "Someone saved the note meanwhile");
    update.mockRejectedValueOnce(changed).mockResolvedValueOnce(existing);
    const onClose = show({ edit: existing });
    fireEvent.click(screen.getByRole("button", { name: "Change the agenda" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Agenda" }), { target: { value: `${item(false)}<p>More</p>` } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(update.mock.calls[1]![1]).toMatchObject({ agendaHtml: `${item(true)}<p>More</p>`, agendaVersion: 2 });
    cleanup();
    update.mockReset();

    notes.mockResolvedValueOnce({ html: "<p>Old</p>", text: "", version: 2 }).mockResolvedValue({ html: "<p>Theirs</p>", text: "", version: 3 });
    update.mockRejectedValue(changed);
    show({ edit: existing });
    fireEvent.click(screen.getByRole("button", { name: "Change the agenda" }));
    fireEvent.change(await screen.findByRole("textbox", { name: "Agenda" }), { target: { value: "<p>Mine</p>" } });
    fireEvent.click(screen.getByRole("button", { name: "Send update" }));
    expect(await screen.findByText("Someone saved the note meanwhile")).toBeTruthy();
    expect(update).toHaveBeenCalledTimes(1);
    expect(box().value).toBe("<p>Mine</p>");
    fireEvent.click(screen.getByRole("button", { name: "Load the latest version" }));
    await waitFor(() => expect(box().value).toBe("<p>Theirs</p>"));
  });

  it("is not offered for one occurrence, nor by a policy without shared notes; hidden names are not offered", async () => {
    show({ edit: { ...existing, recurrence: "FREQ=WEEKLY", occurrenceStart: "2027-03-01T09:00:00Z" } as Meeting });
    expect(screen.queryByRole("button", { name: "Change the agenda" })).toBeNull();
    cleanup();
    session.me = { userId: "me", sharedNotes: false };
    show();
    expect(screen.queryByRole("button", { name: "Add an agenda" })).toBeNull();
    cleanup();
    session.me = { userId: "me" };
    templates.mockResolvedValue([{ id: "t1", name: "Quiet", description: null, personal: false, locked: [], values: { hideAttendeeNames: true } }]);
    show({ from: existing });
    fireEvent.click(screen.getByRole("button", { name: "Add an agenda" }));
    expect(box().dataset.people).toBe("An");
    fireEvent.change((await screen.findByRole("option", { name: "Quiet" })).closest("select")!, { target: { value: "t1" } });
    expect(box().dataset.people).toBe("");
  });
});
