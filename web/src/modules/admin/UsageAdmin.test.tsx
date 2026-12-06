import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { usage: vi.fn(), usageCsvUrl: (from: string, to: string) => `/api/v1/admin/reports/usage/export?from=${from}&to=${to}` };
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { UsageAdmin } = await import("./UsageAdmin");

describe("usage admin", () => {
  it("shows the totals and each person's activity, with the CSV for the same period", async () => {
    reports.usage.mockResolvedValue({ from: "", to: "", activeUsers: 1, chatMessages: 2, channelMessages: 0, callsJoined: 1, callMinutes: 12, people: [
      { userId: "a", displayName: "Ann", email: null, lastActivity: "2026-12-06T08:00:00Z", chatMessages: 2, channelMessages: 0, callsJoined: 1, meetingsOrganized: 1,
        meetingsAttended: 1, callMinutes: 12 },
      { userId: "i", displayName: "Idle", email: null, lastActivity: null, chatMessages: 0, channelMessages: 0, callsJoined: 0, meetingsOrganized: 0, meetingsAttended: 0,
        callMinutes: 0 },
    ] });
    render(<QueryClientProvider client={new QueryClient()}><UsageAdmin /></QueryClientProvider>);
    expect(await screen.findByText(/1 of 2 people active: 2 chat messages/)).toBeTruthy();
    expect(screen.getByText("No activity")).toBeTruthy();
    const [from, to] = reports.usage.mock.calls[0]! as [string, string];
    expect(Date.parse(to) - Date.parse(from)).toBe(30 * 86_400_000);
    expect(screen.getByRole("link", { name: "Download CSV" }).getAttribute("href")).toBe(`/api/v1/admin/reports/usage/export?from=${from}&to=${to}`);
  });
});
