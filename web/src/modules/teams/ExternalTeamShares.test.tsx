import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const external = { teamShares: vi.fn(), inviteTeam: vi.fn(), approveTeam: vi.fn(), removeTeam: vi.fn(), acceptInvite: vi.fn(), declineInvite: vi.fn() };
vi.mock("../../api/externalChannels", () => ({ externalChannelsApi: external }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ExternalTeamInvites, ExternalTeamSharesSection } = await import("./ExternalTeamShares");
const wrap = (node: React.ReactNode) => render(<QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>);

describe("teams of other organisations in a shared channel (T-073)", () => {
  it("invites a team through its owner's address and approves it once accepted", async () => {
    external.teamShares.mockResolvedValue([
      { id: "s1", organisation: "South", ownerName: "Sue", teamName: "Crew", status: 2, expiresAt: "2026-12-22T00:00:00Z" },
      { id: "s2", organisation: "East", ownerName: "Eve", teamName: null, status: 1, expiresAt: "2026-12-22T00:00:00Z" },
    ]);
    external.inviteTeam.mockResolvedValue([]); external.approveTeam.mockResolvedValue([]);
    wrap(<ExternalTeamSharesSection teamId="t1" channelId="c1" />);
    expect(await screen.findByText("Crew")).toBeTruthy();
    expect(screen.getByText("Eve's team")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "Approve" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "Approve" }));
    await waitFor(() => expect(external.approveTeam).toHaveBeenCalledWith("t1", "c1", "s1"));
    fireEvent.change(screen.getByLabelText("Team owner's e-mail address"), { target: { value: "olga@west.test" } });
    fireEvent.click(screen.getByRole("button", { name: "Invite their team" }));
    await waitFor(() => expect(external.inviteTeam).toHaveBeenCalledWith("t1", "c1", "olga@west.test"));
  });

  it("accepts an invite at home with a chosen team of one's own, or declines it", async () => {
    const invite = { shareId: "s1", hostId: "h1", hostName: "North", teamId: "t1", teamName: "Partners", channelId: "c1", channelName: "Joint",
      invitedByName: "Ann", expiresAt: "2026-12-22T00:00:00Z" };
    external.acceptInvite.mockResolvedValue({}); external.declineInvite.mockResolvedValue({});
    wrap(<ExternalTeamInvites invites={[invite]} ownedTeams={[{ id: "crew", name: "Crew" }, { id: "ops", name: "Ops" }]} />);
    expect(screen.getByText(/invited by Ann/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Share it with"), { target: { value: "ops" } });
    fireEvent.click(screen.getByRole("button", { name: /Accept|Add/ }));
    await waitFor(() => expect(external.acceptInvite).toHaveBeenCalledWith(invite, "ops"));
    fireEvent.click(screen.getByRole("button", { name: /Decline/ }));
    await waitFor(() => expect(external.declineInvite).toHaveBeenCalledWith(invite));
  });
});
