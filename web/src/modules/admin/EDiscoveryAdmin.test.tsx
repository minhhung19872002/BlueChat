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
    expect(screen.getByText("1 earlier version")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Download results" }));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalled());
  });

  it("shows what a hit carries beside its own text (BUG-301)", async () => {
    const hit = { conversationId: "c", where: "chat", senderId: "u", senderName: "Ann", sentAt: "2026-12-06T08:00:00Z", deleted: false, versions: 0 };
    ediscovery.search.mockResolvedValue({ total: 2, first: [
      { ...hit, messageId: "m1", text: "", parts: [{ kind: "forwarded", text: "keep the merger quiet", subject: "Merger", writerName: "Bob", sentAt: "2026-12-05T08:00:00Z" }] },
      { ...hit, messageId: "m2", text: "Where to?", parts: [{ kind: "poll", text: "Merger town · Home" }] },
    ] });
    render(<QueryClientProvider client={new QueryClient()}><EDiscoveryAdmin /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Words"), { target: { value: "merger" } });
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    const rows = (await screen.findAllByRole("row")).slice(1).map((row) => row.lastElementChild!.textContent);
    expect(rows[0]).toBe("Forwarded from Bob: Merger · keep the merger quiet");
    expect(rows[1]).toContain("Poll answers: Merger town · Home");
  });

  it("lists files of channels' Files tabs and exports them without any message (BUG-356)", async () => {
    ediscovery.search.mockResolvedValue({ total: 0, first: [], filesTotal: 1, files: [{ fileId: "f", teamId: "t", teamName: "Legal", channelId: "c", channelName: "Deals",
      authorId: "u", authorName: "Bob", savedAt: "2026-12-06T08:00:00Z", name: "merger.docx", size: 10, deleted: true, versions: 2 }] });
    render(<QueryClientProvider client={new QueryClient()}><EDiscoveryAdmin /></QueryClientProvider>);
    fireEvent.change(screen.getByLabelText("Words"), { target: { value: "merger" } });
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    expect(await screen.findByText("1 file found in channels' Files tabs (the newest 100 shown).")).toBeTruthy();
    const row = screen.getByText("Legal · Deals").closest("tr")!;
    expect(row.lastElementChild!.textContent).toBe("merger.docx deleted 2 earlier versions");
    expect((screen.getByRole("button", { name: "Download results" }) as HTMLButtonElement).disabled).toBe(false);
  });
});
