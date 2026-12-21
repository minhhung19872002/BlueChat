import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const request = vi.fn();
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), request: (...args: unknown[]) => request(...args) }));
const { ChatRecordings } = await import("./ChatRecordings");

afterEach(() => { cleanup(); request.mockReset(); });

const show = () => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter>
  <ChatRecordings conversationId="c1" /></MemoryRouter></QueryClientProvider>);

describe("a chat's recordings in its Files tab (T-889)", () => {
  it("lists each with a link to its player, who recorded it and when it expires", async () => {
    request.mockResolvedValue([
      { id: "r2", startedAt: "2026-12-20T09:00:00Z", durationMs: 125_000, audioOnly: true, expiresAt: "2027-02-01T00:00:00Z", startedByName: "Ann" },
      { id: "r1", startedAt: "2026-12-18T09:00:00Z", durationMs: 3_725_000, audioOnly: false, expiresAt: null, startedByName: null },
    ]);
    show();
    const links = await screen.findAllByRole("link", { name: /Recording from/ });
    expect(links.map((l) => l.getAttribute("href"))).toEqual(["/recordings/r2", "/recordings/r1"]);
    expect(screen.getByText(/2:05 · Ann · Audio only · Expires Feb 1, 2027/)).toBeTruthy();
    expect(screen.getByText("1:02:05")).toBeTruthy();
    expect(request).toHaveBeenCalledWith("GET", "/api/v1/chats/c1/recordings");
  });

  it("shows nothing when there is none", async () => {
    request.mockResolvedValue([]);
    const { container } = show();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(container.querySelector(".bc-chat-recordings")).toBeNull();
  });
  it("lists a channel's meeting recordings in its Files tab (T-890)", async () => {
    request.mockResolvedValue([{ id: "r9", startedAt: "2026-12-20T09:00:00Z", durationMs: 5000, audioOnly: false, expiresAt: null, startedByName: "Cy" }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter>
      <ChatRecordings channel={{ teamId: "t1", channelId: "ch1" }} /></MemoryRouter></QueryClientProvider>);
    expect((await screen.findByRole("link", { name: /Recording from/ })).getAttribute("href")).toBe("/recordings/r9");
    expect(request).toHaveBeenCalledWith("GET", "/api/v1/teams/t1/channels/ch1/recordings");
  });
});
