import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const ediscovery = { search: vi.fn(), export: vi.fn() };
vi.mock("../../api/compliance", async (original) => ({ ...(await original<typeof import("../../api/compliance")>()), ediscoveryApi: ediscovery }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { EDiscoveryAdmin } = await import("./EDiscoveryAdmin");

describe("eDiscovery admin", () => {
  it("searches both locations, marks deleted and edited hits, and downloads the export", async () => {
    ediscovery.search.mockResolvedValue({ total: 2, first: [
      { messageId: "m1", conversationId: "c", where: "chat", senderId: "u", senderName: "Bob", sentAt: "2026-12-06T08:00:00Z", text: "keep the merger quiet",
        deleted: true, versions: 0 },
      { messageId: "m2", conversationId: "c", where: "chat", senderId: "a", senderName: "Ann", sentAt: "2026-12-06T07:00:00Z", text: "lunch at noon",
        deleted: false, versions: 1 },
    ] });
    ediscovery.export.mockResolvedValue(new Blob(["zip"]));
    const createObjectURL = vi.fn(() => "blob:x");
    Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() });
    render(<QueryClientProvider client={new QueryClient()}><EDiscoveryAdmin /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Words"), { target: { value: " merger " } });
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    expect(await screen.findByText("2 messages found (the newest 100 shown).")).toBeTruthy();
    expect(ediscovery.search.mock.calls[0]![0]).toEqual({ text: "merger", locations: 3 });
    expect(screen.getByText("deleted")).toBeTruthy();
    expect(screen.getByText("1 earlier versions")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Download results" }));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalled());
  });
});
