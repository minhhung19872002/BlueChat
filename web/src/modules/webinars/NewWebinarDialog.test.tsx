import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const meetings = { bookableRooms: vi.fn(() => Promise.resolve([])), setRoom: vi.fn() };
const webinars = { create: vi.fn(), templates: vi.fn(() => Promise.resolve([] as unknown[])), removeTemplate: vi.fn() };
vi.mock("../../api/meetings", () => ({ meetingsApi: meetings }));
vi.mock("../../api/webinars", async (original) => ({ ...(await original<typeof import("../../api/webinars")>()), webinarsApi: webinars }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { NewWebinarDialog } = await import("./NewWebinarDialog");
const show = () => render(<QueryClientProvider client={new QueryClient()}>
  <NewWebinarDialog day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} />
</QueryClientProvider>);

describe("saving or publishing a new webinar (T-860)", () => {
  it("saves a draft with Save draft or Ctrl+S, and publishes the site at once with Publish site", async () => {
    webinars.create.mockResolvedValue({ id: "w1", title: "Launch", joinCode: "123" });
    show();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Launch" } });
    fireEvent.click(screen.getByRole("button", { name: "Save draft" }));
    await waitFor(() => expect(webinars.create).toHaveBeenLastCalledWith(expect.objectContaining({ title: "Launch", publish: false })));
    cleanup();
    show();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Launch" } });
    fireEvent.click(screen.getByRole("button", { name: "Publish site" }));
    await waitFor(() => expect(webinars.create).toHaveBeenLastCalledWith(expect.objectContaining({ publish: true })));
    cleanup();
    show();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Launch" } });
    fireEvent.keyDown(window, { key: "s", code: "KeyS", ctrlKey: true });
    await waitFor(() => expect(webinars.create).toHaveBeenCalledTimes(3));
    expect(webinars.create).toHaveBeenLastCalledWith(expect.objectContaining({ publish: false }));
  });
});

describe("when a webinar ends (T-1019)", () => {
  it("lasts to the end typed, and neither saves nor publishes one that ends before it starts", async () => {
    webinars.create.mockResolvedValue({ id: "w3", title: "Workshop", joinCode: "1" });
    show();
    fireEvent.change(screen.getByLabelText(/^Title/), { target: { value: "Workshop" } });
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "09:30" } });
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Save draft" }).disabled).toBe(true);
    expect(screen.getByRole<HTMLButtonElement>("button", { name: "Publish site" }).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "15:20" } });
    fireEvent.click(screen.getByRole("button", { name: "Publish site" }));
    await waitFor(() => expect(webinars.create).toHaveBeenCalledWith(expect.objectContaining({ startAt: "2027-03-01T10:00:00.000Z", endAt: "2027-03-01T15:20:00.000Z" })));
  });
});

describe("your saved templates (T-862)", () => {
  it("fills in everything but the date and time from a template, and deletes one", async () => {
    webinars.templates.mockResolvedValue([{ id: "tp1", name: "Demo day", description: "Monthly", title: "Monthly demo", descriptionHtml: "<p>What shipped</p>",
      minutes: 90, presenters: [{ userId: "sp", displayName: "Speaker" }],
      settings: { public: false, capacity: 40, requireApproval: true, waitlist: true, registrationOpen: true, questions: [{ id: "team", label: "Team", required: true }] } }]);
    webinars.create.mockResolvedValue({ id: "w2", title: "Monthly demo", joinCode: "456" });
    webinars.removeTemplate.mockResolvedValue(undefined);
    show();
    fireEvent.change(await screen.findByLabelText("Your saved templates"), { target: { value: "tp1" } });
    expect((screen.getByLabelText(/^Title/) as HTMLInputElement).value).toBe("Monthly demo");
    fireEvent.click(screen.getByRole("button", { name: "Publish site" }));
    await waitFor(() => expect(webinars.create).toHaveBeenLastCalledWith(expect.objectContaining({
      title: "Monthly demo", descriptionHtml: "<p>What shipped</p>", presenterIds: ["sp"],
      settings: expect.objectContaining({ public: false, capacity: 40, waitlist: true, requireApproval: true }),
    })));
    const [from, to] = [webinars.create.mock.lastCall![0].startAt, webinars.create.mock.lastCall![0].endAt] as [string, string];
    expect((new Date(to).getTime() - new Date(from).getTime()) / 60_000).toBe(90);
    cleanup();
    show();
    fireEvent.change(await screen.findByLabelText("Your saved templates"), { target: { value: "tp1" } });
    fireEvent.click(screen.getByRole("button", { name: "Delete this template" }));
    await waitFor(() => expect(webinars.removeTemplate).toHaveBeenCalledWith("tp1"));
  });
});

