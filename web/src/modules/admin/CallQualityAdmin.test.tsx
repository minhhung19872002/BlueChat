import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { callQuality: vi.fn(), callQualityOfCall: vi.fn() };
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CallQualityAdmin } = await import("./CallQualityAdmin");

describe("call quality admin", () => {
  it("shows the totals, the poor share by connection and opens a call's minutes", async () => {
    reports.callQuality.mockResolvedValue({
      totals: { calls: 2, reports: 10, poor: 3, unclassified: 2, poorShare: 0.375 },
      byConnection: [{ connection: "relay", reports: 4, poor: 2, poorShare: 0.5 }],
      worstCalls: [{ callId: "c1", startedAt: "2026-12-06T08:00:00Z", people: 2, reports: 6, poor: 3, rttMsMax: 650, lossMax: 0.2, jitterMsMax: 45 }],
    });
    reports.callQualityOfCall.mockResolvedValue([{ userId: "u", displayName: "Bob", from: "2026-12-06T08:01:00Z", to: "2026-12-06T08:02:00Z", quality: 1,
      audioPackets: 3000, rttMsAvg: 650, rttMsMax: 900, lossUpAvg: 0.01, lossDownAvg: 0.02, jitterMsAvg: 5, connection: "relay" }]);
    render(<QueryClientProvider client={new QueryClient()}><CallQualityAdmin /></QueryClientProvider>);
    expect(await screen.findByText(/2 calls, 10 minutes reported: 3 poor \(37.5 % of those judged\)/)).toBeTruthy();
    expect(screen.getByText("50 %")).toBeTruthy();
    expect(screen.getByText("3 / 6")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Minutes" }));
    expect(await screen.findByText("Bob")).toBeTruthy();
    expect(screen.getByRole("cell", { name: "Poor" })).toBeTruthy();
    expect(reports.callQualityOfCall).toHaveBeenCalledWith("c1");
    fireEvent.change(screen.getByLabelText("Period"), { target: { value: "30" } });
    const [from, to] = reports.callQuality.mock.calls.at(-1)! as [string, string];
    expect(Date.parse(to) - Date.parse(from)).toBe(30 * 86_400_000);
  });
});
