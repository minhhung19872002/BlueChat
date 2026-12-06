import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const barriers = { list: vi.fn(), createSegment: vi.fn(), deleteSegment: vi.fn(), createBarrier: vi.fn(), deleteBarrier: vi.fn(), dlp: vi.fn(), createDlp: vi.fn(), deleteDlp: vi.fn() };
vi.mock("../../api/compliance", async (original) => ({ ...(await original<typeof import("../../api/compliance")>()), barriersApi: barriers }));
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), api: { people: () => Promise.resolve([]) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { BarriersDlpAdmin } = await import("./BarriersDlpAdmin");

describe("barriers and DLP admin", () => {
  it("lists a barrier between two segments, adds one, and adds a DLP policy with keywords", async () => {
    barriers.list.mockResolvedValue({ segments: [{ id: "a", name: "Trading", userIds: ["1"] }, { id: "b", name: "Research", userIds: ["2", "3"] }],
      barriers: [{ id: "x", segmentA: "a", segmentB: "b" }] });
    barriers.dlp.mockResolvedValue([{ id: "d", name: "Cards", types: 1, keywords: [], locations: 3, enabled: true }]);
    barriers.createBarrier.mockResolvedValue({});
    barriers.createDlp.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><BarriersDlpAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText(/Trading ⟷ Research/)).toBeTruthy();
    expect(screen.getAllByText("Credit card numbers")[0]!.tagName).toBe("SPAN");
    fireEvent.change(screen.getByLabelText("Segment"), { target: { value: "b" } });
    fireEvent.change(screen.getByLabelText("cannot reach segment"), { target: { value: "a" } });
    fireEvent.click(screen.getByRole("button", { name: "Add barrier" }));
    await waitFor(() => expect(barriers.createBarrier).toHaveBeenCalledWith("b", "a"));
    const form = screen.getByRole("form", { name: "New DLP policy" });
    fireEvent.change(form.querySelector("input")!, { target: { value: "Project words" } });
    fireEvent.click(screen.getByLabelText("Credit card numbers", { selector: "input" }));
    fireEvent.change(screen.getByLabelText("Words or phrases (comma-separated)"), { target: { value: "Bình Minh, ,  launch " } });
    fireEvent.click(screen.getByRole("button", { name: "Add DLP policy" }));
    await waitFor(() => expect(barriers.createDlp).toHaveBeenCalledWith({ name: "Project words", types: 2, keywords: ["Bình Minh", "launch"], locations: 3, enabled: true, allowOverride: false }));
  });
});
