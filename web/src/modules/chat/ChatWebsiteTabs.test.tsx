import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatWebsiteTabs } from "./ChatWebsiteTabs";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const { api } = vi.hoisted(() => ({ api: { chatTabs: vi.fn(), addChatTab: vi.fn(), renameChatTab: vi.fn(), removeChatTab: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
const { appsApi } = vi.hoisted(() => ({ appsApi: { available: vi.fn() } }));
vi.mock("../../api/apps", () => ({ appsApi }));
const { listeners } = vi.hoisted(() => ({ listeners: [] as ((event: { type: string; payload: unknown }) => void)[] }));
vi.mock("../../realtime/gateway", () => ({ onEvent: (listener: (event: { type: string; payload: unknown }) => void) => {
  listeners.push(listener);
  return () => listeners.splice(listeners.indexOf(listener), 1);
} }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const wiki = { id: "w1", name: "Wiki", url: "https://wiki.example.com/" };
const view = (canChange: boolean) => render(<QueryClientProvider client={new QueryClient()}><ChatWebsiteTabs conversationId="c1" canChange={canChange} /></QueryClientProvider>);

describe("a chat's website tabs (T-043)", () => {
  it("opens each site in a new browser tab, adds, renames and removes", async () => {
    api.chatTabs.mockResolvedValue([wiki]);
    api.addChatTab.mockResolvedValue({});
    api.renameChatTab.mockResolvedValue({});
    api.removeChatTab.mockResolvedValue({});
    view(true);
    const link = await screen.findByRole("link", { name: "Wiki" });
    expect(link.getAttribute("target")).toBe("_blank");
    expect(link.getAttribute("rel")).toBe("noopener noreferrer");

    fireEvent.click(screen.getByRole("button", { name: "posts.addTab" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.tabName" }), { target: { value: " Plan " } });
    fireEvent.change(screen.getByLabelText("posts.tabUrl"), { target: { value: "https://plan.example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.saveTab" }));
    await waitFor(() => expect(api.addChatTab).toHaveBeenCalledWith("c1", "Plan", "https://plan.example.com", undefined));

    fireEvent.click(screen.getByRole("button", { name: "posts.renameTab" }));
    fireEvent.change(screen.getByRole("textbox", { name: "posts.tabName" }), { target: { value: "Docs" } });
    // Renaming saves; it does not say "add tab" (BUG-137).
    fireEvent.click(screen.getByRole("button", { name: "chat.save" }));
    await waitFor(() => expect(api.renameChatTab).toHaveBeenCalledWith("c1", "w1", "Docs"));

    fireEvent.click(screen.getByRole("button", { name: "posts.removeTab" }));
    await waitFor(() => expect(api.removeChatTab).toHaveBeenCalledWith("c1", "w1"));
  });

  it("only shows the sites to someone who may not change them, and reloads when the chat's tabs change", async () => {
    api.chatTabs.mockResolvedValue([wiki]);
    view(false);
    await screen.findByRole("link", { name: "Wiki" });
    expect(screen.queryByRole("button", { name: "posts.addTab" })).toBeNull();
    expect(screen.queryByRole("button", { name: "posts.removeTab" })).toBeNull();
    api.chatTabs.mockResolvedValue([wiki, { id: "w2", name: "Board", url: "https://board.example.com/" }]);
    listeners.forEach((listener) => listener({ type: "chat.tabs.changed", payload: { conversationId: "c1" } }));
    expect(await screen.findByRole("link", { name: "Board" })).toBeTruthy();
  });

  it("adds an app's tab and opens it in the chat, not in a new browser tab (T-086, D87)", async () => {
    const board = { id: "a1", name: "Board", contentUrl: "https://board.example.com/tab", validDomains: [] };
    api.chatTabs.mockResolvedValue([wiki, { id: "t2", name: "Our board", url: board.contentUrl, app: board }]);
    api.addChatTab.mockResolvedValue({});
    appsApi.available.mockResolvedValue([board]);
    const onOpen = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <ChatWebsiteTabs conversationId="c1" canChange websiteAllowed={false} selected="app:t2" onOpen={onOpen} />
    </QueryClientProvider>);
    const tab = await screen.findByRole("tab", { name: "Our board" });
    expect(tab.getAttribute("aria-selected")).toBe("true");
    expect(screen.queryByRole("link", { name: "Our board" })).toBeNull();
    fireEvent.click(tab);
    expect(onOpen).toHaveBeenCalledWith("t2");
    // With website tabs not allowed, a member still removes an app's tab but not the website's.
    expect(screen.getByRole("button", { name: "posts.removeTab" })).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "posts.addTab" }));
    await screen.findByRole("option", { name: "Board" });
    expect(screen.queryByRole("option", { name: "posts.tabWebsite" })).toBeNull();
    expect(screen.queryByLabelText("posts.tabUrl")).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "posts.tabName" }), { target: { value: "Tasks" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.saveTab" }));
    await waitFor(() => expect(api.addChatTab).toHaveBeenCalledWith("c1", "Tasks", "", "a1"));
  });
});
