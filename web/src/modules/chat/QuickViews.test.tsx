import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const api = vi.hoisted(() => ({
  activity: vi.fn(), followedPosts: vi.fn(), reminders: vi.fn(), saveSettings: vi.fn(), activityRead: vi.fn(),
}));
const navigate = vi.hoisted(() => vi.fn());
vi.mock("../../api/client", () => ({ api }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("../activity/ActivityPage", () => ({ activityTarget: (entry: { conversationId: string }) => `/chat?c=${entry.conversationId}` }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("react-router-dom", async (original) => ({ ...(await original<typeof import("react-router-dom")>()), useNavigate: () => navigate }));

import { useSession } from "../../store/session";
import { DraftsPanel, FollowedPanel, MentionsPanel, QuickViewsSection, modeOf, orderOf, shows } from "./QuickViews";

afterEach(() => { cleanup(); vi.clearAllMocks(); });
beforeEach(() => {
  useSession.setState({ settings: { ...useSession.getState().settings, quickViews: {}, quickViewOrder: [], quickViewsCollapsed: false } });
  api.saveSettings.mockImplementation(async (s: unknown) => s);
});

function wrap(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><MemoryRouter>{node}</MemoryRouter></QueryClientProvider>);
}

const mention = (id: string, kind: number, read: boolean) => ({ id, kind, read, conversationId: `c-${id}`, messageId: `m-${id}`, actorName: "Ann", place: "Kho", preview: `text ${id}` });

describe("quick views (T-047)", () => {
  it("lists drafts of chats and channels together, newest first, opens them and throws them away (T-943)", () => {
    const [onOpen, onDiscard, onDiscardChannel] = [vi.fn(), vi.fn(), vi.fn()];
    const reply = { teamId: "t1", channelId: "c1", postId: "p1", teamName: "Kho", channelName: "Chung", postTitle: "Ca", subject: null, text: "Mai em", html: null, updatedAt: "2026-12-23T09:00:00Z" };
    wrap(<DraftsPanel drafts={[{ conversationId: "x", text: "chào", replyToMessageId: null, importance: 0, updatedAt: "2026-12-23T08:00:00Z", html: null }]} channelDrafts={[reply]}
      titleOf={() => "Lan"} onOpen={onOpen} onDiscard={onDiscard} onDiscardChannel={onDiscardChannel} />);
    const rows = [...document.querySelectorAll(".bc-chat-saved-item strong")].map((row) => row.textContent);
    expect(rows).toEqual(["Chung · Kho", "Lan"]);
    fireEvent.click(screen.getByRole("button", { name: /Mai em/ }));
    expect(navigate).toHaveBeenCalledWith("/teams?team=t1&channel=c1&post=p1");
    fireEvent.click(screen.getByRole("button", { name: /chào/ }));
    expect(onOpen).toHaveBeenCalledWith("x");
    const [first, second] = screen.getAllByRole("button", { name: "quickViews.discardDraft" });
    fireEvent.click(first!);
    fireEvent.click(second!);
    expect(onDiscardChannel).toHaveBeenCalledWith(reply);
    expect(onDiscard).toHaveBeenCalledWith("x");
  });

  it("shows a view by its choice: when it has messages, always, when unread, or never", () => {
    expect([shows("auto", false, 0), shows("auto", true, 0), shows("always", false, 0), shows("unread", true, 0), shows("unread", true, 2), shows("hide", true, 3)])
      .toEqual([false, true, true, false, true, false]);
    expect(modeOf({ quickViews: {} }, "saved")).toBe("always");
    expect(modeOf({ quickViews: { saved: "unread" } }, "saved")).toBe("always");
    expect(orderOf({ quickViewOrder: ["reminders", "nope", "mentions"] })).toEqual(["reminders", "mentions", "tagMentions", "followed", "drafts", "saved", "discover"]);
  });

  it("lists the views that have something, bold with a count while unread, and saves each choice and the order", async () => {
    api.activity.mockResolvedValue([mention("a", 0, false), mention("b", 3, true)]);
    api.followedPosts.mockResolvedValue([]);
    api.reminders.mockResolvedValue([]);
    const onSelect = vi.fn();
    wrap(<QuickViewsSection selected={null} onSelect={onSelect} drafts={[]} />);
    const mentions = await screen.findByRole("button", { name: /quickViews.view.mentions/ });
    expect(mentions.className).toContain("bc-quick-views-unread");
    expect(screen.getByRole("button", { name: "quickViews.view.tagMentions" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "quickViews.view.followed" })).toBeNull();
    expect(screen.queryByRole("button", { name: "quickViews.view.drafts" })).toBeNull();
    expect(screen.getByRole("button", { name: "quickViews.view.saved" })).toBeTruthy();
    expect(screen.getByRole("button", { name: /quickViews.title/ }).className).toContain("bc-quick-views-unread");
    fireEvent.click(mentions);
    expect(onSelect).toHaveBeenCalledWith("mentions");

    fireEvent.click(screen.getByRole("button", { name: "quickViews.customize" }));
    const manage = screen.getByRole("group", { name: "quickViews.customize" });
    fireEvent.change(within(manage).getByLabelText("quickViews.view.saved"), { target: { value: "hide" } });
    await waitFor(() => expect(screen.queryByRole("button", { name: "quickViews.view.saved" })).toBeNull());
    expect(api.saveSettings.mock.calls.at(-1)![0].quickViews).toEqual({ saved: "hide" });
    // The first view cannot go up; the second (tag mentions) goes before it.
    const ups = within(manage).getAllByRole("button", { name: "quickViews.moveUp" });
    expect((ups[0] as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(ups[1]!);
    await waitFor(() => expect(api.saveSettings.mock.calls.at(-1)![0].quickViewOrder).toEqual(["tagMentions", "mentions", "followed", "drafts", "saved", "reminders", "discover"]));
    // Dragging a view in the list onto another puts it in that place (T-047).
    fireEvent.dragStart(screen.getByRole("button", { name: /^quickViews.view.mentions/ }));
    fireEvent.dragOver(screen.getByRole("button", { name: /^quickViews.view.tagMentions/ }));
    fireEvent.drop(screen.getByRole("button", { name: /^quickViews.view.tagMentions/ }));
    await waitFor(() => expect(api.saveSettings.mock.calls.at(-1)![0].quickViewOrder).toEqual(["mentions", "tagMentions", "followed", "drafts", "saved", "reminders", "discover"]));
  });

  it("collapses the section and keeps that choice", async () => {
    api.activity.mockResolvedValue([]); api.followedPosts.mockResolvedValue([]); api.reminders.mockResolvedValue([]);
    wrap(<QuickViewsSection selected={null} onSelect={vi.fn()} drafts={[]} />);
    fireEvent.click(screen.getByRole("button", { name: /quickViews.title/ }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "quickViews.view.saved" })).toBeNull());
    expect(api.saveSettings.mock.calls.at(-1)![0].quickViewsCollapsed).toBe(true);
  });

  it("opens a mention where it happened and marks it read; opens a followed thread at its post", async () => {
    api.activity.mockResolvedValue([mention("a", 0, false)]);
    api.activityRead.mockResolvedValue({});
    wrap(<MentionsPanel />);
    fireEvent.click(await screen.findByText("text a"));
    expect(api.activityRead).toHaveBeenCalledWith("a", true);
    expect(navigate).toHaveBeenCalledWith("/chat?c=c-a&m=m-a");
    cleanup();
    api.followedPosts.mockResolvedValue([{ teamId: "t", teamName: "Kho", channelId: "ch", channelName: "Chung", postId: "p", subject: null, text: "stock", authorId: "u",
      lastActivityAt: "2026-12-13T00:00:00Z", unread: 2 }]);
    wrap(<FollowedPanel />);
    fireEvent.click(await screen.findByText("stock"));
    expect(navigate).toHaveBeenCalledWith("/teams?team=t&channel=ch&post=p");
  });
});
