import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { teamUsage: vi.fn(), teamUsageCsvUrl: (days: number) => `/team-usage/export?days=${days}` };
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamUsageAdmin } = await import("./TeamUsageAdmin");
const none = { activeUsers: 0, activeGuests: 0, activeExternal: 0, activeChannels: 0, activeSharedChannels: 0, meetings: 0, posts: 0, replies: 0, mentions: 0, reactions: 0,
  urgentMessages: 0 };

describe("team usage (T-905)", () => {
  it("lists every team, finds one by name, and downloads the chosen period", async () => {
    reports.teamUsage.mockResolvedValue({ days: 30, activeTeams: 1, teams: [
      { ...none, teamId: "a", name: "Warehouse", visibility: 1, posts: 42, lastActivity: "2026-12-06T08:00:00Z" },
      { ...none, teamId: "b", name: "Quiet", visibility: 0, lastActivity: null }] });
    render(<QueryClientProvider client={new QueryClient()}><TeamUsageAdmin /></QueryClientProvider>);
    expect(await screen.findByText("1 of 2 teams active.")).toBeTruthy();
    expect(screen.getByRole("cell", { name: "42" })).toBeTruthy();
    expect(screen.getByText("No activity")).toBeTruthy();
    fireEvent.change(screen.getByRole("searchbox"), { target: { value: "ware" } });
    expect(screen.queryByText("Quiet")).toBeNull();
    fireEvent.change(screen.getByRole("combobox"), { target: { value: "180" } });
    expect(await screen.findByText("1 of 2 teams active.")).toBeTruthy();
    expect(reports.teamUsage).toHaveBeenLastCalledWith(180);
    expect(screen.getByRole("link", { name: "Download CSV" }).getAttribute("href")).toBe("/team-usage/export?days=180");
  });
});
