import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const external = { list: vi.fn(), members: vi.fn(), posts: vi.fn(), post: vi.fn(), reply: vi.fn(), addMember: vi.fn() };
vi.mock("../../api/externalChannels", () => ({ externalChannelsApi: external }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ExternalChannelsPanel } = await import("./ExternalChannelsPanel");
const joint = { hostId: "h1", hostName: "North", teamId: "t1", teamName: "Partners", channelId: "c1", channelName: "Joint work" };
const message = (id: string, senderId: string, bodyText: string) => ({ id, senderId, bodyText, sentAt: "2026-12-07T08:00:00Z" });

describe("channels of other organisations (D92)", () => {
  it("shows the host's posts with names and replies there as oneself", async () => {
    external.members.mockResolvedValue([{ userId: "u-ann", displayName: "Ann", email: null, role: 0 }]);
    external.posts.mockResolvedValue([{ postId: "p1", subject: null, post: message("m1", "u-ann", "Welcome, partners"), replyCount: 0, lastActivityAt: "", replies: [] }]);
    external.reply.mockResolvedValue({});
    render(<QueryClientProvider client={new QueryClient()}><ExternalChannelsPanel channels={[joint]} formatTime={() => "now"} onClose={() => undefined} /></QueryClientProvider>);
    expect(await screen.findByText("Welcome, partners")).toBeTruthy();
    expect(await screen.findByText("Ann")).toBeTruthy();
    expect(screen.getByText(/hosted by North/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Reply"), { target: { value: "Thanks from South" } });
    fireEvent.submit(screen.getByLabelText("Reply").closest("form")!);
    await waitFor(() => expect(external.reply).toHaveBeenCalledWith(joint, "p1", "Thanks from South"));
  });
});
