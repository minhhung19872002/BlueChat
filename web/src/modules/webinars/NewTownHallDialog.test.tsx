import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const meetings = { bookableRooms: vi.fn(), setRoom: vi.fn(), options: vi.fn() };
const externalPresenters = vi.hoisted(() => vi.fn());
const townHalls = { create: vi.fn() };
vi.mock("../../api/meetings", () => ({ meetingsApi: meetings }));
vi.mock("../../api/townhalls", () => ({ townHallsApi: townHalls }));
const templates = vi.hoisted(() => vi.fn(() => Promise.resolve([] as unknown[])));
vi.mock("../../api/webinars", async (original) => ({ ...(await original<typeof import("../../api/webinars")>()), webinarsApi: { templates: () => templates(), externalPresenters: (id: string) => externalPresenters(id) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { NewTownHallDialog } = await import("./NewTownHallDialog");

describe("a room for a town hall (T-523)", () => {
  it("shows each room free or busy at the event's time, blocks a busy one and books the chosen one", async () => {
    meetings.bookableRooms.mockResolvedValue([
      { id: "hall", name: "Main hall", building: null, capacity: 200, available: true },
      { id: "atrium", name: "Atrium", building: null, capacity: 80, available: false },
    ]);
    townHalls.create.mockResolvedValue({ id: "th1", title: "All hands", joinCode: "123" });
    meetings.setRoom.mockResolvedValue({ id: "th1", title: "All hands", joinCode: "123", roomName: "Main hall" });
    const created = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={created} />
    </QueryClientProvider>);
    expect((await screen.findByRole<HTMLOptionElement>("option", { name: /Atrium.*busy/ })).disabled).toBe(true);
    expect(meetings.bookableRooms).toHaveBeenCalledWith("2027-03-01T10:00:00.000Z", "2027-03-01T11:00:00.000Z");
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "All hands" } });
    fireEvent.change(screen.getByLabelText("Room"), { target: { value: "hall" } });
    fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
    await waitFor(() => expect(meetings.setRoom).toHaveBeenCalledWith("th1", "hall"));
    expect(created).toHaveBeenCalledWith(expect.objectContaining({ roomName: "Main hall" }));
  });
});

describe("when a town hall ends (T-1019)", () => {
  it("lasts to the end typed, 30 hours at most, and is not scheduled while that end cannot be", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    townHalls.create.mockResolvedValue({ id: "th4", title: "Telethon", joinCode: "9" });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={vi.fn()} onCreated={vi.fn()} />
    </QueryClientProvider>);
    const schedule = () => screen.getByRole<HTMLButtonElement>("button", { name: "Schedule" });
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Telethon" } });
    expect(screen.queryByLabelText("All day")).toBeNull();
    fireEvent.change(screen.getByLabelText("End date"), { target: { value: "2027-03-02" } });
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "16:01" } });
    expect(screen.getByRole("alert").textContent).toBe("A meeting or event can last 30 hours at most.");
    expect(schedule().disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "16:00" } });
    fireEvent.click(schedule());
    await waitFor(() => expect(townHalls.create).toHaveBeenCalledWith(expect.objectContaining({ startAt: "2027-03-01T10:00:00.000Z", endAt: "2027-03-02T16:00:00.000Z" })));
  });
});

describe("a town hall from one's own template (T-920)", () => {
  it("offers town hall templates only, fills in all but the time and sends which one it was", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    const base = { description: null, descriptionHtml: "<p>Numbers &amp; plans</p>", minutes: 120, presenters: [{ userId: "lan", displayName: "Lan" }] };
    templates.mockResolvedValue([{ ...base, id: "t1", name: "Quarterly", title: "Quarter review", settings: null, townHallPublic: true },
      { ...base, id: "w1", name: "Demo webinar", title: "Demo", settings: { public: true } }]);
    townHalls.create.mockResolvedValue({ id: "th3", title: "Quarter review", joinCode: "7" });
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={vi.fn()} onCreated={vi.fn()} />
    </QueryClientProvider>);
    const pick = await screen.findByLabelText("Your saved templates");
    expect([...pick.querySelectorAll("option")].map((o) => o.textContent)).not.toContain("Demo webinar");
    fireEvent.change(pick, { target: { value: "t1" } });
    fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
    await waitFor(() => expect(townHalls.create).toHaveBeenCalledWith({ title: "Quarter review", descriptionHtml: "<p>Numbers &amp; plans</p>",
      startAt: "2027-03-01T10:00:00.000Z", endAt: "2027-03-01T12:00:00.000Z", timeZone: "UTC", presenterIds: ["lan"], public: true, discoverable: true, templateId: "t1" }));
  });
});

describe("a copy of a town hall (T-1016)", () => {
  const source = { id: "old", title: "Results", descriptionHtml: "<p><b>Q3</b> numbers</p>", startAt: "2027-02-01T13:15:00Z", endAt: "2027-02-01T14:00:00Z", timeZone: "UTC",
    invitees: [{ userId: "lan", email: null, displayName: "Lan", required: true, response: 1 }, { userId: "minh", email: null, displayName: "Minh", required: true, response: 0 }],
  } as unknown as import("../../api/meetings").Meeting;
  const show = (day: string) => render(<QueryClientProvider client={new QueryClient()}>
    <NewTownHallDialog day={new Date(day)} timeZone="UTC" from={source} onClose={vi.fn()} onCreated={vi.fn()} />
  </QueryClientProvider>);

  it("is filled in from it, all but the day, and says who else is invited again", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    meetings.options.mockResolvedValue({ presenterIds: ["lan"], lobbyBypass: "Everyone" });
    externalPresenters.mockResolvedValue([{ id: "x", name: "Sam", email: "sam@ext.test", link: null }]);
    townHalls.create.mockResolvedValue({ id: "new", title: "Results", joinCode: "8" });
    show("2027-03-01T00:00:00Z");
    expect(await screen.findByText(/2 more invited people and external presenters are invited again/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Schedule" }));
    // The details nobody touched keep their formatting.
    await waitFor(() => expect(townHalls.create).toHaveBeenCalledWith({ title: "Results", descriptionHtml: "<p><b>Q3</b> numbers</p>",
      startAt: "2027-03-01T13:15:00.000Z", endAt: "2027-03-01T14:00:00.000Z", timeZone: "UTC", presenterIds: ["lan"], public: true, discoverable: false, duplicateOf: "old" }));
  });

  it("is on the next day its time has not gone by when copied from a day gone by, and is not scheduled before its presenters are known", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    meetings.options.mockRejectedValue(new Error("No connection"));
    externalPresenters.mockResolvedValue([]);
    show("2020-01-01T00:00:00Z");
    const [date, time] = [screen.getByLabelText<HTMLInputElement>("Date").value, screen.getByLabelText<HTMLInputElement>("Start").value];
    expect(time).toBe("13:15");
    const ahead = Date.parse(`${date}T${time}:00Z`) - Date.now();
    expect(ahead > 0 && ahead <= 86_400_000).toBe(true);
    expect((await screen.findByRole("alert")).textContent).toBe("No connection");
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Schedule" }).disabled).toBe(true);
  });
});

describe("keyboard shortcuts in the town hall form (T-846)", () => {
  it("schedules with Ctrl+S once there is a title, and Esc asks before discarding what was typed", async () => {
    meetings.bookableRooms.mockResolvedValue([]);
    townHalls.create.mockResolvedValue({ id: "th2", title: "Q&A", joinCode: "9" });
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <NewTownHallDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={onClose} onCreated={vi.fn()} />
    </QueryClientProvider>);
    await waitFor(() => expect(meetings.bookableRooms).toHaveBeenCalled());
    fireEvent.keyDown(window, { key: "s", code: "KeyS", ctrlKey: true });
    expect(townHalls.create).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Q&A" } });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(confirm).toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
    confirm.mockRestore();
    fireEvent.keyDown(window, { key: "s", code: "KeyS", ctrlKey: true });
    await waitFor(() => expect(townHalls.create).toHaveBeenCalled());
  });
});
