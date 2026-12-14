import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const teamsAnalytics = vi.fn();
const teamAnalytics = vi.fn();
vi.mock("../../api/client", () => ({ api: {
  teamsAnalytics: (days: number) => teamsAnalytics(days), teamAnalytics: (id: string, days: number) => teamAnalytics(id, days),
} }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { TeamAnalyticsPanel } = await import("./TeamAnalyticsPanel");

const show = (teamId: string | null, onTeam = vi.fn()) => render(<QueryClientProvider client={new QueryClient()}>
  <TeamAnalyticsPanel teamId={teamId} onTeam={onTeam} onClose={vi.fn()} /></QueryClientProvider>);

describe("team analytics (T-593)", () => {
  it("lists my teams with active people, guests, posts and replies, changes the period and opens a team", async () => {
    teamsAnalytics.mockResolvedValue([{ teamId: "t1", name: "Store", private: true, people: 12, activeUsers: 5, activeGuests: 1, posts: 9, replies: 30 }]);
    const onTeam = vi.fn();
    show(null, onTeam);
    const row = (await screen.findByRole("button", { name: /Store/ })).closest("tr")!;
    expect([...row.querySelectorAll("td")].map((cell) => cell.textContent)).toEqual(["12", "5", "1", "9", "30"]);
    expect(teamsAnalytics).toHaveBeenCalledWith(30);
    fireEvent.change(screen.getByLabelText("Date range"), { target: { value: "7" } });
    await waitFor(() => expect(teamsAnalytics).toHaveBeenCalledWith(7));
    fireEvent.click(await screen.findByRole("button", { name: /Store/ }));
    expect(onTeam).toHaveBeenCalledWith("t1");
  });

  it("shows one team's users, engagement and meetings, and a channel's on choosing it", async () => {
    const channel = (id: string, name: string, posts: number) => ({ channelId: id, name, type: 0, users: 4, activeUsers: 2, posts, replies: 1, mentions: 0, reactions: 2, meetings: 1 });
    teamAnalytics.mockResolvedValue({ teamId: "t1", name: "Store", days: 30, users: 4, activeUsers: 3, activeGuests: 0, posts: 7, replies: 2, mentions: 1,
      reactions: 4, meetings: 2, channels: [channel("c1", "General", 5), channel("c2", "Stock", 2)] });
    const onTeam = vi.fn();
    show("t1", onTeam);
    const figure = (label: string) => screen.getByText(label, { selector: "dt" }).nextElementSibling!.textContent;
    await screen.findByRole("heading", { name: "Analytics: Store" });
    expect(figure("Posts")).toBe("7");
    expect(figure("Active guests")).toBe("0");
    fireEvent.change(screen.getByLabelText("Channel"), { target: { value: "c2" } });
    expect(figure("Posts")).toBe("2");
    expect(screen.queryByText("Active guests")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Analytics across teams" }));
    expect(onTeam).toHaveBeenCalledWith(null);
  });
});
