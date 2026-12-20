import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const { externalChannelsApi } = vi.hoisted(() => ({ externalChannelsApi: { list: vi.fn(), activity: vi.fn() } }));
vi.mock("../../api/externalChannels", () => ({ externalChannelsApi }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { OtherOrgsActivity } = await import("./OtherOrgsActivity");

const channel = (hostId: string, hostName: string, channelId: string) => ({ hostId, hostName, teamId: "t", teamName: "T", channelId, channelName: "C", meId: "me" });
const entry = (id: string, read: boolean) => ({ id, kind: 0, actorId: "u", actorName: "Lan", conversationId: null, messageId: null, teamId: "t", channelId: "c1",
  postId: null, preview: "see this", place: "Partners · Launch", detail: null, createdAt: "2026-12-15T08:00:00Z", read });

function Where() { return <p>at {useLocation().pathname + useLocation().search}</p>; }

function show() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MemoryRouter initialEntries={["/activity"]}>
    <Routes><Route path="/activity" element={<OtherOrgsActivity />} /><Route path="/teams" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
}

describe("activity in other organisations (T-675)", () => {
  it("shows nothing without shared channels elsewhere", async () => {
    externalChannelsApi.list.mockResolvedValue([]);
    show();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(screen.queryByRole("button", { name: /Activity in other organisations/ })).toBeNull();
  });

  it("reads each organisation's activity once, counts what is unread and leads to its shared channels", async () => {
    externalChannelsApi.list.mockResolvedValue([channel("h1", "Contoso", "c1"), channel("h1", "Contoso", "c2"), channel("h2", "Fabrikam", "c3")]);
    externalChannelsApi.activity.mockImplementation((c: { hostId: string }) => Promise.resolve(c.hostId === "h1" ? [entry("a1", false), entry("a2", true)] : []));
    show();
    await waitFor(() => expect(externalChannelsApi.activity).toHaveBeenCalledTimes(2));
    const toggle = await screen.findByRole("button", { name: /Activity in other organisations/ });
    await waitFor(() => expect(toggle.textContent).toContain("1 unread"));
    expect(externalChannelsApi.activity).toHaveBeenCalledTimes(2);
    fireEvent.click(toggle);
    expect(screen.getByRole("heading", { name: "Contoso" })).toBeTruthy();
    expect(screen.getAllByText(/see this/)).toHaveLength(2);
    expect(screen.getByText("Nothing new there.")).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: "Open their shared channels" })[0]!);
    expect(await screen.findByText("at /teams?external=1")).toBeTruthy();
  });

  it("filters the panel by category: unread, mentions, replies, reactions (T-841)", async () => {
    externalChannelsApi.list.mockResolvedValue([channel("h1", "Contoso", "c1")]);
    externalChannelsApi.activity.mockResolvedValue([
      { ...entry("m", false), preview: "mention one" }, { ...entry("r", true), kind: 5, preview: "reply one" },
      { ...entry("x", true), kind: 6, preview: "reaction one" },
    ]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: /Activity in other organisations/ }));
    await screen.findByText(/mention one/);
    const only = (name: string) => { fireEvent.click(screen.getByRole("button", { name })); return screen.getByRole("region", { name: "Contoso" }).textContent ?? ""; };
    expect(only("Unread")).toContain("mention one");
    expect(only("Unread")).not.toContain("reply one");
    expect(only("Replies")).toContain("reply one");
    expect(only("Reactions")).toContain("reaction one");
    expect(only("Reactions")).not.toContain("mention one");
    expect(only("@Mentions")).toContain("mention one");
    expect(only("All")).toContain("reaction one");
  });
});
