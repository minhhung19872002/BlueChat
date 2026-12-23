import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const reports = { teamUsage: vi.fn(), teamUsageTrend: vi.fn(), teamUsageCsvUrl: (days: number) => `/team-usage/export?days=${days}` };
vi.mock("../../api/reports", () => ({ reportsApi: reports }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamUsageAdmin } = await import("./TeamUsageAdmin");
const none = { activeUsers: 0, activeGuests: 0, activeExternal: 0, activeChannels: 0, activeSharedChannels: 0, meetings: 0, posts: 0, replies: 0, mentions: 0, reactions: 0,
  urgentMessages: 0 };

describe("team usage (T-905)", () => {
  it("draws the chosen measure day by day, walked with the arrow keys, and as a table (T-929)", async () => {
    const day = (d: string, posts: number) => ({ day: d, activeTeams: 1, activePeople: 2, posts, replies: 0, reactions: 0 });
    reports.teamUsage.mockResolvedValue({ days: 7, activeTeams: 1, teams: [], trend: [day("2026-12-01", 3), day("2026-12-02", 12), day("2026-12-03", 5)] });
    render(<QueryClientProvider client={new QueryClient()}><TeamUsageAdmin /></QueryClientProvider>);
    fireEvent.change(await screen.findByRole("combobox", { name: "Show" }), { target: { value: "posts" } });
    const plot = screen.getByRole("slider", { name: "Posts" });
    fireEvent.focus(plot);
    expect(plot.getAttribute("aria-valuetext")).toBe("Dec 3: 5");
    fireEvent.keyDown(plot, { key: "ArrowLeft" });
    expect(plot.getAttribute("aria-valuetext")).toBe("Dec 2: 12");
    expect(screen.getByRole("cell", { name: "12", hidden: true })).toBeTruthy();
  });

  it("draws one team's own days, without the count of teams (T-933)", async () => {
    const day = (d: string, activePeople: number) => ({ day: d, activeTeams: 1, activePeople, posts: 0, replies: 0, reactions: 0 });
    reports.teamUsage.mockResolvedValue({ days: 30, activeTeams: 1, teams: [{ ...none, teamId: "a", name: "Warehouse", visibility: 1, lastActivity: null }],
      trend: [day("2026-12-01", 9), day("2026-12-02", 9)] });
    reports.teamUsageTrend.mockResolvedValue([day("2026-12-01", 2), day("2026-12-02", 4)]);
    render(<QueryClientProvider client={new QueryClient()}><TeamUsageAdmin /></QueryClientProvider>);
    fireEvent.change(await screen.findByRole("combobox", { name: "Team" }), { target: { value: "a" } });
    expect((await screen.findByRole("slider", { name: "Active people" })).getAttribute("aria-valuetext")).toBe("Dec 2: 4");
    expect(reports.teamUsageTrend).toHaveBeenCalledWith("a", 30);
    expect(screen.queryByRole("option", { name: "Active teams" })).toBeNull();
  });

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
