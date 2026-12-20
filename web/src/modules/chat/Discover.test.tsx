import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const api = vi.hoisted(() => ({ discover: vi.fn(), saveSettings: vi.fn(), followPost: vi.fn() }));
const navigate = vi.hoisted(() => vi.fn());
vi.mock("../../api/client", () => ({ api }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, o?: Record<string, unknown>) => o?.name ? `${key}:${o.name}` : key, i18n: { language: "en" } }) }));
vi.mock("react-router-dom", async (original) => ({ ...(await original<typeof import("react-router-dom")>()), useNavigate: () => navigate }));

import { useSession } from "../../store/session";
import { DiscoverPanel } from "./Discover";

const post = (id: string, extra: Record<string, unknown> = {}) => ({ teamId: "t1", teamName: "Kho", channelId: "c1", channelName: "Chung", postId: id,
  subject: null, text: `text ${id}`, authorId: "ben", authorName: "Ben", lastActivityAt: "2026-12-20T10:00:00Z", replies: 2, following: false, ...extra });

afterEach(() => { cleanup(); vi.clearAllMocks(); localStorage.removeItem("bc.discover.labels"); });
beforeEach(() => {
  useSession.setState({ settings: { ...useSession.getState().settings, discoverHiddenPosts: [], discoverHiddenPeople: [], discoverHiddenChannels: [] } });
  api.saveSettings.mockImplementation(async (s: unknown) => s);
  api.followPost.mockResolvedValue({});
});

function wrap() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><MemoryRouter><DiscoverPanel /></MemoryRouter></QueryClientProvider>);
}

describe("Discover (T-840)", () => {
  it("lists posts, opens and follows them, hides a person's posts and shows them again from its settings", async () => {
    api.discover.mockResolvedValue([post("p1"), post("p2", { authorId: "cy", authorName: "Cy", following: true })]);
    wrap();
    const first = await screen.findByRole("article", { name: "text p1" });
    expect(first.textContent).toContain("Chung · Kho");
    fireEvent.click(within(first).getByRole("button", { name: "discover.open" }));
    expect(navigate).toHaveBeenCalledWith("/teams?team=t1&channel=c1&post=p1");
    fireEvent.click(within(first).getByRole("button", { name: "discover.follow" }));
    expect(api.followPost).toHaveBeenCalledWith("t1", "c1", "p1", true);
    expect(within(first).getByRole("button", { name: "discover.unfollow" }).getAttribute("aria-pressed")).toBe("true");
    // Fewer than a page: the end of the feed.
    expect(screen.getByText("discover.caughtUp")).toBeTruthy();

    fireEvent.click(within(first).getByRole("button", { name: "discover.more:text p1" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "discover.hidePerson:Ben" }));
    await waitFor(() => expect(api.saveSettings.mock.calls.at(-1)![0].discoverHiddenPeople).toEqual(["ben"]));
    fireEvent.click(screen.getByRole("button", { name: "discover.settings" }));
    const hidden = screen.getByRole("group", { name: "discover.settings" });
    expect(hidden.textContent).toContain("discover.kind.discoverHiddenPeople:Ben");
    fireEvent.click(within(hidden).getByRole("button", { name: "discover.unhide:Ben" }));
    await waitFor(() => expect(api.saveSettings.mock.calls.at(-1)![0].discoverHiddenPeople).toEqual([]));
  });

  it("asks for older posts from the last one's time while pages are full", async () => {
    const page = Array.from({ length: 20 }, (_, i) => post(`p${i}`, { lastActivityAt: `2026-12-20T10:${String(59 - i).padStart(2, "0")}:00Z` }));
    api.discover.mockResolvedValueOnce(page).mockResolvedValueOnce([post("old")]);
    wrap();
    fireEvent.click(await screen.findByRole("button", { name: "discover.more_posts" }));
    await screen.findByRole("article", { name: "text old" });
    expect(api.discover).toHaveBeenLastCalledWith("2026-12-20T10:40:00Z", 20);
  });
});
