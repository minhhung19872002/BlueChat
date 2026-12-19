import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { api } = vi.hoisted(() => ({ api: { channelDetails: vi.fn(), channelPins: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ChannelDetailsPanel } = await import("./ChannelDetailsPanel");

const pin = (id: string, text: string) => ({ postId: id, subject: null, text, authorId: "u1", authorName: "Ann", pinnedAt: "2026-12-19T10:00:00Z", pinnedBy: "u1" });

describe("channel details (T-737)", () => {
  it("shows the description, people, the three newest pins with all of them on demand, and updates", async () => {
    api.channelDetails.mockResolvedValue({
      description: "Project A work", memberCount: 2, members: [{ userId: "u1", displayName: "Ann" }, { userId: "u2", displayName: "Ben" }],
      recentContributors: [{ userId: "u2", displayName: "Ben" }], pinned: [pin("p4", "four"), pin("p3", "three"), pin("p2", "two")], pinnedCount: 4,
      updates: [{ kind: "memberAdded", userId: "u2", displayName: "Ben", at: "2026-12-18T10:00:00Z" }, { kind: "channelCreated", userId: null, displayName: null, at: "2026-12-01T10:00:00Z" }],
    });
    api.channelPins.mockResolvedValue({ posts: [pin("p4", "four"), pin("p3", "three"), pin("p2", "two"), pin("p1", "one")], youMayPin: true });
    const onOpenPost = vi.fn();
    const onSeeAllPeople = vi.fn();
    const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}><ChannelDetailsPanel teamId="t1" channelId="c1" channelName="Project" onOpenPost={onOpenPost}
      onSeeAllPeople={onSeeAllPeople} onClose={onClose} /></QueryClientProvider>);
    expect(await screen.findByText("Project A work")).toBeTruthy();
    const people = screen.getByRole("region", { name: "People" });
    expect(people.textContent).toContain("Recent contributors");
    expect(people.textContent).toContain("(2)");
    const pinned = screen.getByRole("region", { name: "Pinned posts" });
    expect(pinned.querySelectorAll("li")).toHaveLength(3);
    fireEvent.click(screen.getByRole("button", { name: "Pinned (4)" }));
    await waitFor(() => expect(pinned.querySelectorAll("li")).toHaveLength(4));
    fireEvent.click(screen.getByRole("button", { name: /one/ }));
    expect(onOpenPost).toHaveBeenCalledWith("p1");
    expect(screen.getByText(/Ben joined/)).toBeTruthy();
    expect(screen.getByText(/The channel was created/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "See all" }));
    expect(onSeeAllPeople).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Close channel details" }));
    expect(onClose).toHaveBeenCalled();
  });
});
