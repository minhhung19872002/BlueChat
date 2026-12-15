import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const recaps = vi.fn();
const get = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { recaps: (filters: unknown) => recaps(filters), get: (id: string) => get(id) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { RecapsDialog } = await import("./RecapsDialog");

describe("meeting recaps (T-346)", () => {
  it("lists past meetings with what their recap holds, filters them and opens one", async () => {
    recaps.mockResolvedValue([
      { meetingId: "m1", title: "Design review", type: 0, organizerId: "o", lastMetAt: "2026-12-12T09:00:00Z", attended: true, hasRecording: true, hasNotes: false },
      { meetingId: "m2", title: "Weekly sync", type: 0, organizerId: "o", lastMetAt: "2026-12-10T09:00:00Z", attended: false, hasRecording: false, hasNotes: true },
    ]);
    get.mockResolvedValue({ id: "m1", title: "Design review" });
    const onOpen = vi.fn();
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RecapsDialog onOpen={onOpen} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("Design review")).toBeTruthy();
    expect(screen.getByText("Weekly sync")).toBeTruthy();
    expect(screen.getByText("You attended")).toBeTruthy();
    expect(screen.getByText("Recording")).toBeTruthy();
    expect(screen.getByText("Notes")).toBeTruthy();
    expect(recaps).toHaveBeenLastCalledWith({ q: "", attended: false, recorded: false, missed: false, followed: false });

    fireEvent.click(screen.getByRole("checkbox", { name: /Only recorded meetings/ }));
    fireEvent.change(screen.getByRole("searchbox", { name: "Search past meetings" }), { target: { value: " design " } });
    await waitFor(() => expect(recaps).toHaveBeenLastCalledWith({ q: "design", attended: false, recorded: true, missed: false, followed: false }));

    fireEvent.click((await screen.findAllByRole("button", { name: "Recap" }))[0]!);
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith({ id: "m1", title: "Design review" }));
  });

  it("filters to missed and followed meetings and marks followed ones (T-613)", async () => {
    recaps.mockResolvedValue([
      { meetingId: "m1", title: "Design review", type: 0, organizerId: "o", lastMetAt: "2026-12-12T09:00:00Z", attended: false, hasRecording: false, hasNotes: false, followed: true },
    ]);
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RecapsDialog onOpen={vi.fn()} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("Following")).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: /Only meetings I missed/ }));
    await waitFor(() => expect(recaps).toHaveBeenLastCalledWith({ q: "", attended: false, recorded: false, missed: true, followed: false }));
    fireEvent.click(screen.getByRole("checkbox", { name: /Only meetings I follow/ }));
    await waitFor(() => expect(recaps).toHaveBeenLastCalledWith({ q: "", attended: false, recorded: false, missed: true, followed: true }));
  });

  it("says when there is nothing yet", async () => {
    recaps.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RecapsDialog onOpen={vi.fn()} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("No past meetings found.")).toBeTruthy();
  });
});
