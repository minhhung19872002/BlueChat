import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const request = vi.fn();
vi.mock("../../api/client", async (original) => ({ ...(await original<typeof import("../../api/client")>()), request: (...args: unknown[]) => request(...args) }));
const { ChatMessageItem } = await import("./ChatMessageItem");

afterEach(() => { cleanup(); request.mockReset(); });

const show = () => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter>
  <ChatMessageItem message={{ id: "m1", author: "", text: "The recording is ready.", files: [], own: false, system: true,
    link: { href: "/recordings/r1", label: "Watch the recording", recordingId: "r1" } }} actions={{}} />
</MemoryRouter></QueryClientProvider>);

describe("a recording's expiry in the chat (T-887)", () => {
  it("shows when it expires beside the notice", async () => {
    request.mockResolvedValue({ status: 2, expiresAt: "2027-01-20T10:00:00Z" });
    show();
    expect(await screen.findByText(/Expires Jan 20, 2027/)).toBeTruthy();
    expect(request).toHaveBeenCalledWith("GET", "/api/v1/recordings/r1");
  });

  it("says it has expired, and says nothing for one that does not expire", async () => {
    request.mockResolvedValue({ status: 4, expiresAt: "2026-12-01T10:00:00Z" });
    show();
    expect(await screen.findByText(/Expired/)).toBeTruthy();
    cleanup();
    request.mockResolvedValue({ status: 2, expiresAt: null });
    show();
    await screen.findByRole("link", { name: "Watch the recording" });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(screen.queryByText(/Expire/)).toBeNull();
  });
});
