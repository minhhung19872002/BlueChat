import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const list = vi.hoisted(() => vi.fn());
const cancel = vi.hoisted(() => vi.fn());
vi.mock("../../api/meetings", () => ({ meetingsApi: { list: (from: Date, to: Date) => list(from, to), cancel: (id: string) => cancel(id) } }));
const duplicate = vi.hoisted(() => vi.fn());
const saveTemplate = vi.hoisted(() => vi.fn());
const templates = vi.hoisted(() => vi.fn(async () => [] as unknown[]));
const discoverPast = vi.hoisted(() => vi.fn(() => Promise.resolve([] as unknown[])));
const discover = vi.hoisted(() => vi.fn(() => Promise.resolve([] as unknown[])));
vi.mock("../../api/webinars", async (original) => ({
  ...(await original<typeof import("../../api/webinars")>()),
  webinarsApi: { duplicate: (id: string) => duplicate(id), saveTemplate: (...args: unknown[]) => saveTemplate(...args), templates: () => templates(), discover: () => discover(), discoverPast: () => discoverPast() },
}));
vi.mock("../../store/session", () => ({
  useSession: (select: (s: unknown) => unknown) => select({ me: { userId: "me" }, settings: { timeZone: "UTC" } }),
}));
vi.mock("../webinars/NewWebinarDialog", () => ({ NewWebinarDialog: () => <div role="dialog" aria-label="new webinar" /> }));
vi.mock("../webinars/NewTownHallDialog", () => ({ NewTownHallDialog: ({ from }: { from?: { title: string } }) => <div role="dialog" aria-label={from ? `copy of ${from.title}` : "new town hall"} /> }));
vi.mock("../webinars/TownHallPresentersDialog", () => ({ TownHallPresentersDialog: ({ meeting }: { meeting: { title: string } }) => <div role="dialog" aria-label={`presenters of ${meeting.title}`} /> }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: EventsPage } = await import("./EventsPage");

const at = (days: number) => new Date(Date.now() + days * 86_400_000).toISOString();
const meeting = (id: string, type: number, days: number, extra: Record<string, unknown> = {}) => ({
  id, title: id, type, startAt: at(days), endAt: at(days + 0.05), organizerId: "other", joinCode: `code-${id}`, cancelled: false,
  invitees: [], ...extra,
});

describe("Events (T-834)", () => {
  it("reaches events further ahead and further back, 62 days at a time", async () => {
    const far = [meeting("Spring fair", 4, 60, { organizerId: "me" }), meeting("Now", 4, 3, { organizerId: "me" }), meeting("Last autumn", 5, -80, { organizerId: "me" })];
    // As the API: what overlaps the span; the running one stands in each span asked for.
    list.mockImplementation(async (from: Date, to: Date) => far.filter((m) => m.title === "Now" || (new Date(m.startAt) < to && new Date(m.endAt) > from)));
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByText("Now");
    expect(screen.queryByText("Spring fair")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Show later events" }));
    await screen.findByText("Spring fair");
    expect(screen.queryByText("Last autumn")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Show earlier events" }));
    await screen.findByText("Last autumn");
    expect(screen.getAllByText("Now")).toHaveLength(1);
    for (const [from, to] of list.mock.calls as [Date, Date][]) expect(Math.round((to.getTime() - from.getTime()) / 86_400_000)).toBe(62);
  });

  it("adds external presenters to a town hall of mine that is still to come (T-864)", async () => {
    list.mockResolvedValue([meeting("Launch", 4, 3, { organizerId: "me" }), meeting("Next hall", 5, 2, { organizerId: "me" }), meeting("Old hall", 5, -2, { organizerId: "me" }),
      meeting("Off hall", 5, 4, { organizerId: "me", cancelled: true })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByText("Next hall");
    fireEvent.click(screen.getByRole("button", { name: "External presenters" }));
    expect(screen.getByRole("dialog", { name: "presenters of Next hall" })).toBeTruthy();
  });

  it("manages the events I run, lets attendees discover the ones they are invited to, and keeps plain meetings out", async () => {
    list.mockResolvedValue([
      meeting("Launch", 4, 3, { organizerId: "me" }),
      meeting("All hands", 5, -2, { organizerId: "me" }),
      meeting("Panel", 4, 5, { eventStaff: true }),
      meeting("Product tour", 4, 7),
      meeting("Standup", 0, 1, { organizerId: "me" }),
    ]);
    cancel.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    const upcoming = await screen.findByRole("region", { name: "Upcoming" });
    await waitFor(() => expect(within(upcoming).getAllByRole("listitem")).toHaveLength(2));
    expect(upcoming.textContent).toContain("Launch");
    expect(upcoming.textContent).toContain("Panel");
    expect(screen.getByRole("region", { name: "Past" }).textContent).toContain("All hands");
    expect(document.body.textContent).not.toContain("Standup");
    // A webinar opens its event page; I organise Launch, so I may cancel it; Panel I only present.
    const launch = within(upcoming).getAllByRole("listitem")[0]!;
    expect(within(launch).getByRole("link", { name: "Open" }).getAttribute("href")).toBe("/webinar/code-Launch");
    expect(within(within(upcoming).getAllByRole("listitem")[1]!).queryByRole("button", { name: "Cancel event" })).toBeNull();
    fireEvent.click(within(launch).getByRole("button", { name: "Cancel event" }));
    // The confirmation's own button.
    await waitFor(() => expect(screen.getAllByRole("button", { name: "Cancel event" }).length).toBeGreaterThan(1));
    fireEvent.click(screen.getAllByRole("button", { name: "Cancel event" }).at(-1)!);
    await waitFor(() => expect(cancel).toHaveBeenCalledWith("Launch"));
    // The window asked for: a month behind and a month ahead.
    const [from, to] = list.mock.calls[0] as [Date, Date];
    expect(Math.round((to.getTime() - from.getTime()) / 86_400_000)).toBe(62);

    fireEvent.click(screen.getByRole("tab", { name: "Discover" }));
    const invited = screen.getByRole("region", { name: "Upcoming" });
    expect(within(invited).getAllByRole("listitem")).toHaveLength(1);
    expect(invited.textContent).toContain("Product tour");
    expect(within(invited).queryByRole("button", { name: "Cancel event" })).toBeNull();
  });

  it("creates webinars and town halls from the hub", async () => {
    list.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "New webinar" }));
    expect(screen.getByRole("dialog", { name: "new webinar" })).toBeTruthy();
  });
});

describe("event drafts and duplicating (T-860, T-861)", () => {
  it("lists my drafts on their own, and duplicates a webinar I organise", async () => {
    list.mockResolvedValue([
      meeting("Launch", 4, 3, { organizerId: "me" }),
      meeting("Draft talk", 4, 9, { organizerId: "me", eventDraft: true }),
      meeting("Town", 5, 4, { organizerId: "me" }),
    ]);
    duplicate.mockResolvedValue({ id: "Copy" });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    const drafts = await screen.findByRole("region", { name: "Drafts" });
    expect(within(drafts).getAllByRole("listitem").map((item) => item.querySelector(".bc-event-title")?.textContent)).toEqual(["Draft talk"]);
    const upcoming = screen.getByRole("region", { name: "Upcoming" });
    expect(upcoming.textContent).not.toContain("Draft talk");
    const [launch, town] = within(upcoming).getAllByRole("listitem");
    // A town hall's copy is its form filled in (T-1016); a webinar's is a draft.
    fireEvent.click(within(town!).getByRole("button", { name: "Duplicate" }));
    expect(screen.getByRole("dialog", { name: "copy of Town" })).toBeTruthy();
    expect(duplicate).not.toHaveBeenCalled();
    fireEvent.click(within(launch!).getByRole("button", { name: "Duplicate" }));
    await waitFor(() => expect(duplicate).toHaveBeenCalledWith("Launch"));
    await waitFor(() => expect(list).toHaveBeenCalledTimes(2));
  });
});

describe("save as template (T-862)", () => {
  it("saves a town hall one organises too (T-920)", async () => {
    list.mockResolvedValue([meeting("All hands", 5, 3, { organizerId: "me" }), meeting("Theirs", 5, 4)]);
    saveTemplate.mockResolvedValue({ id: "tp2", name: "All hands" });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Save as template" }));
    fireEvent.click(within(screen.getByRole("form", { name: "Save as template" })).getByRole("button", { name: "Save template" }));
    await waitFor(() => expect(saveTemplate).toHaveBeenCalledWith("All hands", "All hands", "", true, null));
  });

  it("names and describes the template, then says where to find it", async () => {
    list.mockResolvedValue([meeting("Launch", 4, 3, { organizerId: "me" })]);
    saveTemplate.mockResolvedValue({ id: "tp1", name: "Launch kit" });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Save as template" }));
    const form = screen.getByRole("form", { name: "Save as template" });
    expect((within(form).getByLabelText("Template name") as HTMLInputElement).value).toBe("Launch");
    fireEvent.change(within(form).getByLabelText("Template name"), { target: { value: "Launch kit" } });
    fireEvent.change(within(form).getByLabelText("Description"), { target: { value: "For launches" } });
    fireEvent.click(within(form).getByRole("button", { name: "Save template" }));
    await waitFor(() => expect(saveTemplate).toHaveBeenCalledWith("Launch", "Launch kit", "For launches", false, null));
    expect((await screen.findByRole("status")).textContent).toContain("Launch kit");
  });

  it("can take the place of one of my templates of the same kind (T-974)", async () => {
    list.mockResolvedValue([meeting("Launch", 4, 3, { organizerId: "me" })]);
    templates.mockResolvedValue([{ id: "tp1", name: "Launch kit", description: "For launches", settings: {} }, { id: "tp2", name: "All hands", description: null, settings: null }]);
    saveTemplate.mockResolvedValue({ id: "tp1", name: "Launch kit" });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Save as template" }));
    const saveTo = await screen.findByLabelText("Save to");
    expect(within(saveTo).getAllByRole("option").map((option) => option.textContent)).toEqual(["A new template", "Replace Launch kit"]);
    fireEvent.change(saveTo, { target: { value: "tp1" } });
    expect((screen.getByLabelText("Template name") as HTMLInputElement).value).toBe("Launch kit");
    fireEvent.click(screen.getByRole("button", { name: "Save template" }));
    await waitFor(() => expect(saveTemplate).toHaveBeenCalledWith("Launch", "Launch kit", "For launches", false, "tp1"));
  });
});

describe("discovering the organisation's events (T-863)", () => {
  it("lists published webinars I am not in yet under the ones I am invited to", async () => {
    list.mockResolvedValue([meeting("Product tour", 4, 7)]);
    discover.mockResolvedValue([
      { meetingId: "Product tour", title: "Product tour", startAt: at(7), endAt: at(7.05), joinCode: "code-Product tour", organizerName: "Lan", registrationOpen: true },
      { meetingId: "Hiring 101", title: "Hiring 101", startAt: at(9), endAt: at(9.05), joinCode: "111122223333", organizerName: "Minh", registrationOpen: true },
    ]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("tab", { name: "Discover" }));
    const more = await screen.findByRole("region", { name: "More events from your organisation" });
    await waitFor(() => expect(within(more).getAllByRole("listitem")).toHaveLength(1));
    expect(more.textContent).toContain("Hiring 101");
    expect(more.textContent).toContain("Minh");
    expect(within(more).getByRole("link", { name: "Register" }).getAttribute("href")).toBe("/webinar/111122223333");
  });

  it("offers the recordings of past town halls (T-1044)", async () => {
    list.mockResolvedValue([meeting("Product tour", 4, -7, { registered: true, publishedRecordingId: "r7", id: "mine" })]);
    discoverPast.mockResolvedValue([{ meetingId: "mine", title: "Product tour", type: 5, organizerName: "Lan", joinCode: "1", startAt: at(-7), endAt: at(-6.9),
      registrationOpen: false, descriptionHtml: null, live: false, recordingId: "r7" }, { meetingId: "p", title: "Year in review", type: 5, organizerName: "Lan", joinCode: "333", startAt: at(-9), endAt: at(-8.9),
      registrationOpen: false, descriptionHtml: null, live: false, recordingId: "r9" }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    expect(screen.queryByRole("region", { name: "Catch up on past events" })).toBeNull();
    fireEvent.click(await screen.findByRole("tab", { name: "Discover" }));
    const past = await screen.findByRole("region", { name: "Catch up on past events" });
    expect(past.textContent).toContain("Year in review · Lan");
    expect(past.textContent).not.toContain("Product tour");
    expect(within(screen.getByRole("region", { name: "Past" })).getByRole("link", { name: "Watch recording" }).getAttribute("href")).toBe("/recordings/r7");
    expect(within(past).getByRole("link", { name: "Watch recording" }).getAttribute("href")).toBe("/recordings/r9");
  });

  it("filters what I registered for or was invited to, and says where my registration stands (T-1043)", async () => {
    list.mockResolvedValue([meeting("Product tour", 4, 7, { registered: true }), meeting("Partner day", 5, 8)]);
    const webinar = { type: 4, registrationOpen: true, organizerName: "Lan", startAt: at(9), endAt: at(9.05), descriptionHtml: null, live: false };
    discover.mockResolvedValue([{ ...webinar, meetingId: "a", title: "Hiring 101", joinCode: "111", myRegistration: 1 },
      { ...webinar, meetingId: "b", title: "Hiring 102", joinCode: "222", myRegistration: null }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("tab", { name: "Discover" }));
    const more = await screen.findByRole("region", { name: "More events from your organisation" });
    await waitFor(() => expect(within(more).getAllByRole("listitem")).toHaveLength(2));
    const [pending, open] = within(more).getAllByRole("listitem");
    expect(pending!.textContent).toContain("Hiring 101 · Lan · Awaiting approval");
    expect(within(pending!).queryByRole("link", { name: "Register" })).toBeNull();
    expect(within(open!).getByRole("link", { name: "Register" })).toBeTruthy();
    const upcoming = () => screen.getByRole("region", { name: "Upcoming" }).textContent;
    expect(upcoming()).toMatch(/Product tour.*Partner day/);
    fireEvent.change(screen.getByRole("combobox", { name: "Show" }), { target: { value: "registered" } });
    expect(upcoming()).toMatch(/Product tour/);
    expect(upcoming()).not.toMatch(/Partner day/);
    fireEvent.change(screen.getByRole("combobox", { name: "Show" }), { target: { value: "invited" } });
    expect(upcoming()).not.toMatch(/Product tour/);
    expect(upcoming()).toMatch(/Partner day/);
  });

  it("shows the organisation's town halls too, with what they are about, and which are live (T-1042)", async () => {
    list.mockResolvedValue([]);
    const townHall = { type: 5, registrationOpen: false, organizerName: "Lan" };
    discover.mockResolvedValue([
      { ...townHall, meetingId: "a", title: "All hands", startAt: at(-0.01), endAt: at(0.05), joinCode: "111", descriptionHtml: null, live: true },
      { ...townHall, meetingId: "b", title: "Year ahead", startAt: at(3), endAt: at(3.05), joinCode: "222", descriptionHtml: "<p>Plans for 2027</p>", live: false },
    ]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><EventsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("tab", { name: "Discover" }));
    const rows = await waitFor(() => { const found = within(screen.getByRole("region", { name: "More events from your organisation" })).getAllByRole("listitem"); expect(found).toHaveLength(2); return found; });
    expect(rows[0]!.textContent).toContain("Live now");
    expect(within(rows[0]!).getByRole("link", { name: "Watch" }).getAttribute("href")).toBe("/meet/111");
    expect(within(rows[0]!).queryByText("Details")).toBeNull();
    expect(within(rows[1]!).getByRole("link", { name: "Open" }).getAttribute("href")).toBe("/meet/222");
    expect(within(rows[1]!).getByText("Plans for 2027")).toBeTruthy();
  });
});

