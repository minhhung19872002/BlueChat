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
vi.mock("../../api/calendars", () => ({ calendarsApi: { sharedWithMe: () => sharedWithMe(), events: (...args: unknown[]) => events(...args) } }));
vi.mock("../calls/peopleSearch", () => ({ usePeopleSearch: (q: string) => q.length >= 2 ? [{ userId: "u3", displayName: "Chi" }] : [] }));
vi.mock("../../store/session", () => ({
  useSession: (pick: (s: unknown) => unknown) => pick({ settings: { theme: "light", calendarShares: { u2: "busy" } }, setSettings }),
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); localStorage.removeItem("bc.calendar.others"); });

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
    fireEvent.click(screen.getByRole("button", { name: "Share" }));
    await waitFor(() => expect(saveSettings).toHaveBeenCalledWith(expect.objectContaining({ calendarShares: { u3: "details" } })));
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
});
