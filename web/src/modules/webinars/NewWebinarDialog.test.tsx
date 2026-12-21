import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const meetings = { bookableRooms: vi.fn(() => Promise.resolve([])), setRoom: vi.fn() };
const webinars = { create: vi.fn() };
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
