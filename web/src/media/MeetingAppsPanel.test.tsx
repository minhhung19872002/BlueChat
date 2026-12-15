import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { api } from "../api/client";

vi.mock("../modules/apps/AppTabFrame", () => ({ AppTabFrame: ({ name }: { name: string }) => <iframe title={name} /> }));
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

const { MeetingAppsPanel } = await import("./MeetingAppsPanel");

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const closed = vi.fn();
  render(<QueryClientProvider client={client}><MeetingAppsPanel conversationId="chat-1" onClose={closed} /></QueryClientProvider>);
  return closed;
}

describe("the meeting's apps beside the call (T-684)", () => {
  it("lists the meeting chat's tabs: an app opens in the panel, a website in a new browser tab", async () => {
    const tabs = vi.spyOn(api, "chatTabs").mockResolvedValue([
      { id: "t1", name: "Board", url: "", app: { id: "a1", name: "Board", contentUrl: "https://board.example/tab", validDomains: [] } },
      { id: "t2", name: "Wiki", url: "https://wiki.example/", app: null }]);
    const closed = show();
    const wiki = await screen.findByRole("link", { name: "Wiki" });
    expect(tabs).toHaveBeenCalledWith("chat-1");
    expect(wiki.getAttribute("target")).toBe("_blank");
    expect(wiki.getAttribute("rel")).toContain("noopener");
    fireEvent.click(screen.getByRole("button", { name: "Board" }));
    expect(screen.getByTitle("Board")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "Board" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Back to apps" }));
    expect(screen.queryByTitle("Board")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(closed).toHaveBeenCalled();
  });

  it("says where to add apps when the chat has none", async () => {
    vi.spyOn(api, "chatTabs").mockResolvedValue([]);
    show();
    expect(await screen.findByText("No apps yet. Add them as tabs in the meeting chat.")).toBeTruthy();
  });
});
