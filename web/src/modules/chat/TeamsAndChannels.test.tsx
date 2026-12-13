import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { TeamsAndChannels } from "./ChatPage";
import { ChatWorkspace } from "./ChatWorkspace";

afterEach(cleanup);

function Where() {
  const location = useLocation();
  return <p>{location.pathname + location.search}</p>;
}

describe("chats and channels combined (T-015)", () => {
  it("marks a channel with a meeting going on (T-326)", () => {
    const teams = [{ id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General", meetingLive: true }, { id: "c2", name: "Reviews" }] }] as unknown as
      Parameters<typeof TeamsAndChannels>[0]["teams"];
    render(<MemoryRouter><TeamsAndChannels teams={teams} /></MemoryRouter>);
    expect(screen.getAllByRole("img", { name: "Meeting going on now" })).toHaveLength(1);
  });

  it("lists channels only, by name, keeping the team of a name several teams share", () => {
    localStorage.removeItem("bc.channelsOnly");
    const teams = [
      { id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Reviews" }] },
      { id: "t2", name: "Sales", archived: false, channels: [{ id: "c3", name: "General" }, { id: "c4", name: "Leads" }] },
    ] as unknown as Parameters<typeof TeamsAndChannels>[0]["teams"];
    const { container } = render(<MemoryRouter><TeamsAndChannels teams={teams} /></MemoryRouter>);
    fireEvent.click(screen.getByRole("button", { name: "Channels only" }));
    expect(container.querySelectorAll(".bc-chat-team")).toHaveLength(0);
    expect([...container.querySelectorAll(".bc-chat-conversation-copy")].map((row) => row.textContent))
      .toEqual(["# GeneralDesign", "# GeneralSales", "# Leads", "# Reviews"]);
    expect(localStorage.getItem("bc.channelsOnly")).toBe("true");
    // Most recent activity first: a channel never posted in goes last.
    cleanup();
    const active = [
      { id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General", lastActivityAt: "2026-12-01T00:00:00Z" },
        { id: "c2", name: "Reviews", lastActivityAt: "2026-12-07T00:00:00Z" }] },
      { id: "t2", name: "Sales", archived: false, channels: [{ id: "c4", name: "Leads", lastActivityAt: null }] },
    ] as unknown as Parameters<typeof TeamsAndChannels>[0]["teams"];
    const again = render(<MemoryRouter><TeamsAndChannels teams={active} /></MemoryRouter>);
    fireEvent.click(screen.getByRole("button", { name: "Most recent first" }));
    expect([...again.container.querySelectorAll(".bc-chat-conversation-copy")].map((row) => row.textContent)).toEqual(["# Reviews", "# General", "# Leads"]);
    localStorage.removeItem("bc.channelsByRecent");
    cleanup();
    const back = render(<MemoryRouter><TeamsAndChannels teams={teams} /></MemoryRouter>);
    fireEvent.click(screen.getByRole("button", { name: "Channels only" }));
    expect(back.container.querySelectorAll(".bc-chat-team")).toHaveLength(2);
    localStorage.removeItem("bc.channelsOnly");
  });

  it("lists each team's channels under the chats and opens a channel in its team", () => {
    const teams = [
      { id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Reviews" }] },
      { id: "t2", name: "Old", archived: true, channels: [{ id: "c3", name: "General" }] },
    ] as unknown as Parameters<typeof TeamsAndChannels>[0]["teams"];
    render(<MemoryRouter initialEntries={["/chat"]}><Routes>
      <Route path="/chat" element={<TeamsAndChannels teams={teams} />} />
      <Route path="/teams" element={<Where />} />
    </Routes></MemoryRouter>);
    expect(screen.getByRole("group", { name: "Teams and channels" })).toBeTruthy();
    expect(screen.queryByText("Old")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Open Reviews in Design" }));
    expect(screen.getByText("/teams?team=t1&channel=c2")).toBeTruthy();
  });

  it("files a channel in a section through its menu and leaves it out of the teams block (T-014)", () => {
    const teams = [{ id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Reviews" }] }] as unknown as
      Parameters<typeof TeamsAndChannels>[0]["teams"];
    const onMove = vi.fn();
    const sections = [{ id: "s1", name: "Today", sortOrder: 0, conversationIds: ["c2"] }, { id: "s2", name: "Later", sortOrder: 1, conversationIds: [] }];
    render(<MemoryRouter><TeamsAndChannels teams={teams} sections={sections} onMove={onMove} /></MemoryRouter>);
    expect(screen.queryByRole("button", { name: "Open Reviews in Design" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Options for General" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Move to Later" }));
    expect(onMove).toHaveBeenCalledWith("t1", "c1", "s2");
  });

  it("opens a channel right in the chat pane when the chat page asks for it, and marks it open", () => {
    const teams = [{ id: "t1", name: "Design", archived: false, channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Reviews", hostTeamId: "host" }] }] as unknown as
      Parameters<typeof TeamsAndChannels>[0]["teams"];
    const onOpen = vi.fn();
    render(<MemoryRouter><TeamsAndChannels teams={teams} onOpen={onOpen} openId="c1" /></MemoryRouter>);
    expect(screen.getByRole("button", { name: "Open General in Design" }).getAttribute("aria-current")).toBe("true");
    fireEvent.click(screen.getByRole("button", { name: "Open Reviews in Design" }));
    expect(onOpen).toHaveBeenCalledWith("host", "c2");
  });

  it("shows what the chat page puts in the main pane in place of a chat", () => {
    render(<MemoryRouter><ChatWorkspace conversations={[{ id: "g", title: "Group chat" }]} selectedId="g" messages={[]} onSend={vi.fn()}
      mainOverride={<p>channel posts</p>} /></MemoryRouter>);
    expect(screen.getByText("channel posts")).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "Group chat" })).toBeNull();
  });
});
