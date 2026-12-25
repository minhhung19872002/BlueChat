import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

Object.defineProperty(window, "matchMedia", { writable: true, value: (query: string) => ({ matches: false, media: query, onchange: null,
  addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(), dispatchEvent: vi.fn() }) });

const saveSettings = vi.fn((s: unknown) => Promise.resolve(s));
const setSettings = vi.fn();
const sharedWithMe = vi.fn();
const events = vi.fn();
vi.mock("../../api/client", () => ({ api: { saveSettings: (s: unknown) => saveSettings(s), person: (id: string) => Promise.resolve({ displayName: id === "u2" ? "Binh" : "Chi" }) } }));
const getCalendar = vi.fn();
const cancelMeeting = vi.fn((_o: string, _m: string) => Promise.resolve({}));
const respond = vi.fn((_o: string, _m: string, _r: number) => Promise.resolve({}));
const updateMeeting = vi.fn((_o: string, _m: string, _c: unknown) => Promise.resolve({}));
vi.mock("../../api/calendars", () => ({ calendarsApi: { sharedWithMe: () => sharedWithMe(), events: (...args: unknown[]) => events(...args), get: (id: string) => getCalendar(id),
  cancelMeeting: (o: string, m: string) => cancelMeeting(o, m), respond: (o: string, m: string, r: number) => respond(o, m, r),
  updateMeeting: (o: string, m: string, c: unknown) => updateMeeting(o, m, c) } }));
vi.mock("./NewMeetingDialog", () => ({ NewMeetingDialog: (props: { owner: { name: string } }) => <p>new event on {props.owner.name}</p> }));
vi.mock("../calls/peopleSearch", () => ({ usePeopleSearch: (q: string) => q.length >= 2 ? [{ userId: "u3", displayName: "Chi" }] : [] }));
vi.mock("../../store/session", () => ({
  useSession: (pick: (s: unknown) => unknown) => pick({ settings: { theme: "light", calendarShares: { u2: "busy" } }, setSettings }),
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); localStorage.removeItem("bc.calendar.others"); localStorage.removeItem("bc.calendar.added"); localStorage.removeItem("bc.calendar.groups"); localStorage.removeItem("bc.calendar.split"); });

const { OtherCalendars, ShareCalendarDialog } = await import("./SharedCalendars");
const wrap = (node: React.ReactNode) => render(<QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>);

describe("shared calendars (T-557)", () => {
  it("shares my calendar with people at a chosen level and stops sharing", async () => {
    const onClose = vi.fn();
    wrap(<ShareCalendarDialog onClose={onClose} />);
    expect(await screen.findByText("Binh")).toBeTruthy();
    fireEvent.change(screen.getByRole("textbox", { name: "Share with someone in your organization" }), { target: { value: "Ch" } });
    fireEvent.click(screen.getByRole("button", { name: "Add Chi" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Access for Chi" }), { target: { value: "details" } });
    fireEvent.click(screen.getByRole("button", { name: "Stop sharing with Binh" }));
    fireEvent.change(screen.getByRole("combobox", { name: "People in my organization" }), { target: { value: "titles" } });
    fireEvent.click(screen.getByRole("button", { name: "Share" }));
    await waitFor(() => expect(saveSettings).toHaveBeenCalledWith(expect.objectContaining({ calendarShares: { u3: "details" }, calendarOrgAccess: "titles" })));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
  });

  it("shows a shared calendar's events for the day once ticked, with only what is shared", async () => {
    sharedWithMe.mockResolvedValue([{ userId: "u2", displayName: "Binh", access: "busy" }]);
    events.mockResolvedValue([{ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T03:00:00Z", showAs: 0, title: null, location: null,
      descriptionHtml: null, attendees: null }]);
    wrap(<OtherCalendars from={new Date("2026-11-30T00:00:00Z")} to={new Date("2026-12-07T00:00:00Z")} timeZone="UTC" onDay={() => true} />);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Binh" }));
    expect(await screen.findByText("Busy")).toBeTruthy();
    expect(events).toHaveBeenCalledWith("u2", expect.any(Date), expect.any(Date));
    expect(localStorage.getItem("bc.calendar.others")).toBe('["u2"]');
  });

  it("gives the time grid the calendars' events in their colours, and opens the one chosen there (T-958)", async () => {
    localStorage.setItem("bc.calendar.others", '["u3","u2"]');
    sharedWithMe.mockResolvedValue([{ userId: "u2", displayName: "Binh", access: "edit" }, { userId: "u3", displayName: "Chi", access: "titles" }]);
    const review = { startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T03:00:00Z", showAs: 0, title: "Review", location: null, descriptionHtml: null, attendees: null,
      meetingId: "m1", ownerOrganizes: true };
    events.mockImplementation((id: string) => Promise.resolve(id === "u2" ? [review] : []));
    const onShown = vi.fn();
    const onChosen = vi.fn();
    const props = { from: new Date("2026-11-30T00:00:00Z"), to: new Date("2026-12-07T00:00:00Z"), timeZone: "UTC", onDay: () => true, grid: true, onShown, onChosen };
    const client = new QueryClient();
    const view = (chosen: string | null) => <QueryClientProvider client={client}><OtherCalendars {...props} chosen={chosen} /></QueryClientProvider>;
    const { rerender } = render(view(null));
    // In the order they were chosen; the colour goes with the calendar.
    await waitFor(() => expect(onShown).toHaveBeenLastCalledWith([{ userId: "u3", displayName: "Chi", tone: "purple", events: [] },
      { userId: "u2", displayName: "Binh", tone: "orange", events: [review] }], true));
    expect(screen.queryByText("Review")).toBeNull();
    expect(screen.getByRole("button", { name: /Binh/ })).toBeTruthy(); // a new event on a calendar I may edit
    rerender(view("u2|2026-12-02T02:00:00Z|Review"));
    fireEvent.click(await screen.findByRole("button", { name: "Edit for Binh" }));
    expect(await screen.findByRole("group", { name: "Change the event" })).toBeTruthy();
  });

  it("adds the calendar of someone who opens it to the organisation, and says when they do not (T-558)", async () => {
    sharedWithMe.mockResolvedValue([]);
    events.mockResolvedValue([]);
    getCalendar.mockRejectedValueOnce(new Error("404")).mockResolvedValueOnce({ userId: "u3", displayName: "Chi", access: "titles" });
    wrap(<OtherCalendars from={new Date("2026-11-30T00:00:00Z")} to={new Date("2026-12-07T00:00:00Z")} timeZone="UTC" onDay={() => true} />);
    const box = await screen.findByRole("textbox", { name: "Add a calendar" });
    fireEvent.change(box, { target: { value: "Ch" } });
    fireEvent.click(screen.getByRole("button", { name: "Add Chi" }));
    expect((await screen.findByRole("alert")).textContent).toContain("Chi doesn't share");
    fireEvent.change(box, { target: { value: "Ch" } });
    fireEvent.click(screen.getByRole("button", { name: "Add Chi" }));
    expect(((await screen.findByRole("checkbox", { name: "Chi" })) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Remove Chi's calendar" }));
    await waitFor(() => expect(screen.queryByRole("checkbox", { name: "Chi" })).toBeNull());
  });

  it("groups calendars, shows a whole group at once and deletes a group (T-559)", async () => {
    sharedWithMe.mockResolvedValue([{ userId: "u2", displayName: "Binh", access: "busy" }, { userId: "u3", displayName: "Chi", access: "titles" }]);
    events.mockResolvedValue([]);
    wrap(<OtherCalendars from={new Date("2026-11-30T00:00:00Z")} to={new Date("2026-12-07T00:00:00Z")} timeZone="UTC" onDay={() => true} />);
    await screen.findByRole("checkbox", { name: "Binh" });
    fireEvent.change(screen.getByRole("textbox", { name: "New calendar group" }), { target: { value: "Design" } });
    fireEvent.click(screen.getByRole("button", { name: "Create group" }));
    fireEvent.change(screen.getByRole("combobox", { name: "Move Binh to" }), { target: { value: "Design" } });
    fireEvent.change(screen.getByRole("combobox", { name: "Move Chi to" }), { target: { value: "Design" } });
    const group = screen.getByRole("group", { name: "Design" });
    fireEvent.click(group.querySelector("input[type=checkbox]")!);
    expect(JSON.parse(localStorage.getItem("bc.calendar.others")!)).toEqual(["u2", "u3"]);
    fireEvent.click(screen.getByRole("button", { name: "Delete group Design" }));
    expect(screen.queryByRole("group", { name: "Design" })).toBeNull();
    expect(screen.getByRole("checkbox", { name: "Chi" })).toBeTruthy();
  });

  it("cancels for an owner I may edit, answers for one I act for, and schedules on their calendar (T-560)", async () => {
    sharedWithMe.mockResolvedValue([{ userId: "u2", displayName: "Binh", access: "edit" }, { userId: "u3", displayName: "Chi", access: "delegate" }]);
    events.mockImplementation((owner: string) => Promise.resolve(owner === "u2"
      ? [{ startAt: "2026-12-02T02:00:00Z", endAt: "2026-12-02T03:00:00Z", showAs: 0, title: "Sync", location: null, descriptionHtml: null, attendees: [],
        meetingId: "m1", ownerOrganizes: true, ownerResponse: null, invitees: [{ userId: "u9", name: "Dung" }] }]
      : [{ startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T05:00:00Z", showAs: 0, title: "Plan", location: null, descriptionHtml: null, attendees: [],
        meetingId: "m2", ownerOrganizes: false, ownerResponse: 0 }]));
    localStorage.setItem("bc.calendar.others", JSON.stringify(["u2", "u3"]));
    vi.spyOn(window, "confirm").mockReturnValue(true);
    wrap(<OtherCalendars from={new Date("2026-11-30T00:00:00Z")} to={new Date("2026-12-07T00:00:00Z")} timeZone="UTC" onDay={() => true}
      day={new Date("2026-12-02T00:00:00Z")} />);
    fireEvent.click(await screen.findByRole("button", { name: "Cancel for Binh" }));
    await waitFor(() => expect(cancelMeeting).toHaveBeenCalledWith("u2", "m1"));
    fireEvent.click(screen.getByRole("button", { name: "Declined for Chi: Plan" }));
    await waitFor(() => expect(respond).toHaveBeenCalledWith("u3", "m2", 3));
    expect(screen.queryByRole("button", { name: "Cancel for Chi" })).toBeNull();
    // T-564: change the time of Binh's meeting for him; the length stays.
    fireEvent.click(screen.getByRole("button", { name: "Edit for Binh" }));
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "09:30" } });
    fireEvent.change(screen.getByLabelText("Details"), { target: { value: "Bring <notes>" } });
    // T-581: Dung taken off.
    fireEvent.click(screen.getByRole("button", { name: "Remove Dung" }));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(updateMeeting).toHaveBeenCalledWith("u2", "m1", { title: "Sync", startAt: "2026-12-02T09:30:00.000Z", endAt: "2026-12-02T10:30:00.000Z",
      descriptionHtml: "<p>Bring &lt;notes&gt;</p>", removeUserIds: ["u9"] }));
    fireEvent.click(screen.getByRole("button", { name: "New event for Binh" }));
    expect(screen.getByText("new event on Binh")).toBeTruthy();
  });

  it("shows calendars split by default and combined with mine in time order when asked (T-561)", async () => {
    sharedWithMe.mockResolvedValue([{ userId: "u2", displayName: "Binh", access: "titles" }]);
    events.mockResolvedValue([{ startAt: "2026-12-02T03:00:00Z", endAt: "2026-12-02T04:00:00Z", showAs: 0, title: "Binh's review", location: null,
      descriptionHtml: null, attendees: null }]);
    localStorage.setItem("bc.calendar.others", JSON.stringify(["u2"]));
    wrap(<OtherCalendars from={new Date("2026-11-30T00:00:00Z")} to={new Date("2026-12-07T00:00:00Z")} timeZone="UTC" onDay={() => true}
      mine={[{ startAt: "2026-12-02T05:00:00Z", endAt: "2026-12-02T06:00:00Z", title: "My standup" }, { startAt: "2026-12-02T01:00:00Z", endAt: "2026-12-02T02:00:00Z", title: "Early" }]} />);
    const split = await screen.findByRole("checkbox", { name: "Split view" });
    expect((split as HTMLInputElement).checked).toBe(true);
    expect(await screen.findByRole("heading", { name: "Binh" })).toBeTruthy();
    fireEvent.click(split);
    const combined = screen.getByRole("list", { name: "Combined calendars" });
    expect([...combined.querySelectorAll("strong")].map((n) => n.textContent)).toEqual(["Early", "Binh's review", "My standup"]);
    expect(localStorage.getItem("bc.calendar.split")).toBe("0");
  });
});
