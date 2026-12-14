import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

Object.defineProperty(window, "matchMedia", { writable: true, value: (query: string) => ({ matches: false, media: query, onchange: null,
  addListener: vi.fn(), removeListener: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn(), dispatchEvent: vi.fn() }) });

const list = vi.fn();
const events = vi.fn();
vi.mock("../../api/meetings", () => ({ meetingsApi: { list: (...args: unknown[]) => list(...args) } }));
vi.mock("../../api/calendars", () => ({ calendarsApi: {
  sharedWithMe: () => Promise.resolve([{ userId: "u2", displayName: "Binh", access: "details" }]), events: (...args: unknown[]) => events(...args) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { PrintCalendarDialog } = await import("./PrintCalendarDialog");

describe("print calendar (T-563)", () => {
  it("prints the chosen range with selected calendars, a detailed agenda and a mini month", async () => {
    const print = vi.spyOn(window, "print").mockImplementation(() => undefined);
    list.mockResolvedValue([{ id: "m1", title: "Planning", startAt: "2026-12-01T02:00:00Z", endAt: "2026-12-01T03:00:00Z", cancelled: false,
      invitees: [{ displayName: "An", email: null }] }]);
    events.mockResolvedValue([{ startAt: "2026-12-02T04:00:00Z", endAt: "2026-12-02T05:00:00Z", showAs: 0, title: "Binh's sync", location: null,
      descriptionHtml: null, attendees: ["Chi"] }]);
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <PrintCalendarDialog from={new Date("2026-11-30T17:00:00Z")} to={new Date("2026-12-02T17:00:00Z")} timeZone="Asia/Ho_Chi_Minh" onClose={onClose} />
    </QueryClientProvider>);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Binh" }));
    fireEvent.change(screen.getByLabelText("From"), { target: { value: "2026-12-01" } });
    fireEvent.change(screen.getByLabelText("To"), { target: { value: "2026-12-02" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Print detailed agenda" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Mini month" }));
    fireEvent.click(screen.getByRole("button", { name: "Print" }));
    await waitFor(() => expect(print).toHaveBeenCalled());
    const sheet = screen.getByRole("document", { name: "Print calendar" });
    expect(sheet.textContent).toContain("Planning");
    expect(sheet.textContent).toContain("Binh's sync");
    expect(sheet.textContent).toContain("Chi");
    expect(sheet.querySelectorAll("section")).toHaveLength(2);
    expect(sheet.querySelector(".bc-print-minimonth")).toBeTruthy();
    window.dispatchEvent(new Event("afterprint"));
    expect(onClose).toHaveBeenCalled();
  });
});
