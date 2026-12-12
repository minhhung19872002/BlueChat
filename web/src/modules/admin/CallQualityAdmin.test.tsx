import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { callQuality: vi.fn(), callQualityOfCall: vi.fn(), buildingData: vi.fn(), uploadBuildingData: vi.fn() };
let permissions = ["chat.admin.reports.view"];
vi.mock("../../store/session", () => ({ useSession: (pick: (s: { me: { permissions: string[] } }) => unknown) => pick({ me: { permissions } }) }));
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CallQualityAdmin } = await import("./CallQualityAdmin");

describe("call quality admin", () => {
  it("shows the totals, the poor share by connection and opens a call's minutes", async () => {
    reports.callQuality.mockResolvedValue({
      totals: { calls: 2, reports: 10, poor: 3, unclassified: 2, poorShare: 0.375, videoClassified: 4, videoPoor: 1, videoPoorShare: 0.25 },
      byConnection: [{ connection: "relay", reports: 4, poor: 2, poorShare: 0.5 }],
      byWeek: [{ weekStart: "2026-11-30T00:00:00Z", calls: 2, reports: 10, poor: 3, poorShare: 0.375, videoClassified: 4, videoPoor: 1 }],
      byNetwork: [{ network: "wifi", reports: 6, poor: 2, poorShare: 0.333 }, { network: "unknown", reports: 2, poor: 0, poorShare: 0 }],
      byBuilding: [{ building: "Hanoi Lab", reports: 4, poor: 1, poorShare: 0.25 }, { building: null, reports: 6, poor: 2, poorShare: 0.333 }],
      worstCalls: [{ callId: "c1", startedAt: "2026-12-06T08:00:00Z", people: 2, reports: 6, poor: 3, rttMsMax: 650, lossMax: 0.2, jitterMsMax: 45, videoPoor: 1, videoFreezes: 3, videoFreezeMs: 2300 }],
    });
    reports.callQualityOfCall.mockResolvedValue([{ userId: "u", displayName: "Bob", from: "2026-12-06T08:01:00Z", to: "2026-12-06T08:02:00Z", quality: 1,
      audioPackets: 3000, rttMsAvg: 650, rttMsMax: 900, lossUpAvg: 0.01, lossDownAvg: 0.02, jitterMsAvg: 5, connection: "relay",
      videoQuality: 1, videoPackets: 4000, videoFrameLossAvg: 0.62, videoLossAvg: 0.2, nodeLossUpAvg: 0.031, nodeJitterUpMsAvg: 12.4 }]);
    render(<QueryClientProvider client={new QueryClient()}><CallQualityAdmin /></QueryClientProvider>);
    expect(await screen.findByText(/2 calls, 10 minutes reported: 3 poor \(37.5 % of those judged\)/)).toBeTruthy();
    expect(screen.getByText("50 %")).toBeTruthy();
    // By week (spec 10.2): named by its Monday in UTC.
    const weeks = screen.getByRole("table", { name: "By week (from Monday, UTC)" });
    expect(weeks.textContent).toContain("Nov 30, 2026");
    expect(weeks.textContent).toContain("37.5 %");
    const networks = screen.getByRole("table", { name: "By network" });
    expect(networks.textContent).toContain("Wi-Fi");
    expect(networks.textContent).toContain("Unknown (browser did not say)");
    const buildings = screen.getByRole("table", { name: "By building" });
    expect(buildings.textContent).toContain("Hanoi Lab");
    expect(buildings.textContent).toContain("No known network");
    expect(screen.getByText(/Video received: 1 of 4 judged minutes poor \(25 %\)/)).toBeTruthy();
    expect(screen.getByText("3 / 6")).toBeTruthy();
    expect(screen.getByText("3 × 2.3 s")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Minutes" }));
    expect(await screen.findByText("Bob")).toBeTruthy();
    expect(screen.getAllByRole("cell", { name: "Poor" })).toHaveLength(2);
    expect(screen.getByRole("cell", { name: "62 %" })).toBeTruthy();
    // The same minute as the media node received Bob's audio (T-242).
    expect(screen.getByRole("cell", { name: "3.1 % · 12 ms" })).toBeTruthy();
    expect(reports.callQualityOfCall).toHaveBeenCalledWith("c1");
    fireEvent.change(screen.getByLabelText("Period"), { target: { value: "30" } });
    const [from, to] = reports.callQuality.mock.calls.at(-1)! as [string, string];
    expect(Date.parse(to) - Date.parse(from)).toBe(30 * 86_400_000);
  });

  it("uploads building data with tenant.edit and lists the lines a rejected file has wrong", async () => {
    permissions = ["chat.admin.reports.view", "chat.admin.tenant.edit"];
    reports.callQuality.mockResolvedValue({ totals: { calls: 0, reports: 0, poor: 0, unclassified: 0, poorShare: 0 }, byConnection: [], worstCalls: [] });
    reports.buildingData.mockResolvedValue([{ networkIp: "10.20.0.0", networkRange: 25, networkName: "HQ", buildingName: "Hanoi HQ", city: null, country: "VN",
      insideCorp: true, publicIp: null }]);
    reports.uploadBuildingData.mockResolvedValue({ networks: 0, problems: [{ line: 2, problem: "overlap", otherLine: 1 }] });
    render(<QueryClientProvider client={new QueryClient()}><CallQualityAdmin /></QueryClientProvider>);
    expect(await screen.findByText("1 networks in 1 buildings.")).toBeTruthy();
    const file = new File(["10.1.0.0,a,22,A,,,,,,,,,1,0\n10.1.2.0,b,24,B,,,,,,,,,1,0\n"], "buildings.csv", { type: "text/csv" });
    fireEvent.change(screen.getByLabelText("Upload a file"), { target: { files: [file] } });
    expect(await screen.findByText("Line 2: overlaps the network on line 1.")).toBeTruthy();
    await waitFor(() => expect(reports.uploadBuildingData).toHaveBeenCalledWith(expect.stringContaining("10.1.2.0,b,24")));
    permissions = ["chat.admin.reports.view"];
  });
});
