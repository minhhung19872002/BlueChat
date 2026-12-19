import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { api } = vi.hoisted(() => ({ api: { channelDetails: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ChannelCard } = await import("./ChannelCard");

describe("channel card (T-739)", () => {
  it("shows the channel, its team, kind, member count, owners, members, about and the actions", async () => {
    api.channelDetails.mockResolvedValue({ description: "Plans for Q1", memberCount: 3, recentContributors: [], pinned: [], pinnedCount: 0, updates: [],
      members: [{ userId: "u1", displayName: "Ann", owner: true }, { userId: "u2", displayName: "Ben" }, { userId: "u3", displayName: "Chi" }] });
    const onLeave = vi.fn();
    const onCopyLink = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><ChannelCard teamId="t1" channelId="c1" channelName="Plans" teamName="Project" kind="private"
      lastActivityAt="2026-12-19T10:00:00Z" onNotifications={vi.fn()} onCopyLink={onCopyLink} onDetails={vi.fn()} onLeave={onLeave} /></QueryClientProvider>);
    const card = screen.getByRole("dialog");
    expect(card.textContent).toContain("Project · Private");
    expect(await screen.findByText("Owners: Ann")).toBeTruthy();
    expect(screen.getByText("Members: Ben, Chi")).toBeTruthy();
    expect(card.textContent).toContain("Plans for Q1");
    expect(card.textContent).toContain("Latest activity");
    fireEvent.click(screen.getByRole("button", { name: "Get link to channel" }));
    expect(onCopyLink).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Leave the channel" }));
    expect(onLeave).toHaveBeenCalled();
  });
});
