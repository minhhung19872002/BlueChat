import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { TeamsWorkspace } from "./TeamsWorkspace";

vi.mock("../../api/client", () => ({ api: {}, ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const { teamImageUrl } = vi.hoisted(() => ({ teamImageUrl: vi.fn(() => Promise.resolve("blob:team")) }));
vi.mock("../../api/tus", () => ({ teamImageUrl }));
afterEach(cleanup);

describe("teams workspace", () => {
  const teams = [{ id: "t1", name: "Project", channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Ideas" }] }];

  it("lists a channel shared with one of the user's teams there, selecting it by the team it lives in", () => {
    const select = vi.fn();
    const received = [{ id: "t5", name: "Sales", isOwner: true, canDeleteChannels: true, channels: [{ id: "c1", name: "General", isGeneral: true },
      { id: "c9", name: "Joint", isPrivate: true, isShared: true, hostTeamId: "t4" }] }];
    const { rerender } = render(<TeamsWorkspace teams={received} selected={null} onSelect={select} onChannelAction={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: /Joint/ }));
    expect(select).toHaveBeenCalledWith({ teamId: "t4", channelId: "c9" });
    rerender(<TeamsWorkspace teams={received} selected={{ teamId: "t4", channelId: "c9" }} onSelect={select} onChannelAction={vi.fn()} />);
    expect(screen.getByRole("button", { name: /Joint/ }).getAttribute("aria-current")).toBe("true");
    // The receiving team's owners do not delete a channel that lives in another team.
    expect(screen.queryByRole("button", { name: "teams.deleteChannel" })).toBeNull();
  });

  it("marks every channel read with Shift+Enter in the list, not while typing in the search (T-319)", () => {
    const onMarkAllRead = vi.fn();
    render(<TeamsWorkspace teams={teams} selected={null} onMarkAllRead={onMarkAllRead} />);
    fireEvent.keyDown(screen.getByRole("button", { name: /General/ }), { key: "Enter", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(screen.getByPlaceholderText("teams.search"), { key: "Enter", shiftKey: true });
    expect(onMarkAllRead).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(screen.getByRole("button", { name: /General/ }), { key: "Escape", shiftKey: true }); // T-408
    expect(onMarkAllRead).toHaveBeenCalledTimes(2);
  });

  it("moves to the channel list, the posts and the compose box, and replies to the newest post (T-423)", () => {
    vi.useFakeTimers();
    const reply = vi.fn();
    const react = vi.fn();
    const content = <div className="bc-posts">
      <ol>
        <li><div className="bc-post-message" tabIndex={0} data-root="true">Old</div><button type="button" data-action="reply">r1</button></li>
        <li><div className="bc-post-message" tabIndex={0} data-root="true">New<button type="button" data-action="react" aria-expanded="false" onClick={react}>+</button></div><button type="button" data-action="reply" onClick={reply}>r2</button>
          <form className="bc-post-reply"><div contentEditable="true" suppressContentEditableWarning tabIndex={0}>reply box</div></form></li>
      </ol>
      <form className="bc-post-new"><div contentEditable="true" suppressContentEditableWarning tabIndex={0}>new post</div></form>
    </div>;
    render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c2" }} channelContent={content} />);
    fireEvent.keyDown(window, { code: "KeyJ", ctrlKey: true });
    expect(document.activeElement?.textContent).toBe("New+");
    fireEvent.keyDown(window, { code: "KeyL", ctrlKey: true });
    expect(document.activeElement).toBe(screen.getByRole("button", { name: /Ideas/ }));
    fireEvent.keyDown(window, { code: "KeyM", ctrlKey: true });
    expect(document.activeElement?.textContent).toBe("New+");
    fireEvent.keyDown(window, { code: "KeyR", ctrlKey: true });
    expect(document.activeElement?.textContent).toBe("new post");
    fireEvent.keyDown(window, { code: "KeyR", altKey: true, shiftKey: true });
    expect(reply).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(60);
    expect(document.activeElement?.textContent).toBe("reply box");
    fireEvent.keyDown(window, { code: "KeyR", ctrlKey: true, altKey: true }); // T-424
    expect(react).toHaveBeenCalledTimes(1);
    vi.useRealTimers();
  });

  it("opens a channel's nth tab with Alt+1 … Alt+9 (T-431)", () => {
    const opened = vi.fn();
    const content = <div className="bc-channel-tabs" role="tablist">
      <button type="button" role="tab" onClick={() => opened("posts")}>Posts</button><button type="button" role="tab" onClick={() => opened("files")}>Files</button>
    </div>;
    render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c1" }} channelContent={content} />);
    fireEvent.keyDown(window, { code: "Digit2", altKey: true });
    expect(opened).toHaveBeenCalledWith("files");
    expect(document.activeElement?.textContent).toBe("Files");
    fireEvent.keyDown(window, { code: "Digit5", altKey: true }); // no fifth tab
    expect(opened).toHaveBeenCalledTimes(1);
  });

  it("moves a pinned channel and a team with Ctrl+Alt+Shift+Up/Down (T-438)", () => {
    const onMovePinned = vi.fn();
    const onMoveTeam = vi.fn();
    const two = [{ id: "t1", name: "Project", channels: [{ id: "c1", name: "General", pinnedOrder: 1 }, { id: "c2", name: "Ideas", pinnedOrder: 2 }] },
      { id: "t2", name: "Sales", channels: [{ id: "c3", name: "Leads" }] }];
    const { container } = render(<TeamsWorkspace teams={two} selected={null} onMovePinned={onMovePinned} onMoveTeam={onMoveTeam} />);
    const ideas = container.querySelector<HTMLElement>('[data-pinned-channel="c2"]')!;
    fireEvent.keyDown(ideas, { key: "ArrowUp", ctrlKey: true, altKey: true, shiftKey: true });
    expect(onMovePinned).toHaveBeenCalledWith("c2", "c1");
    fireEvent.keyDown(ideas, { key: "ArrowDown", ctrlKey: true, altKey: true, shiftKey: true }); // already last
    expect(onMovePinned).toHaveBeenCalledTimes(1);
    fireEvent.keyDown(container.querySelector<HTMLElement>('[data-team="t1"]')!, { key: "ArrowDown", ctrlKey: true, altKey: true, shiftKey: true });
    expect(onMoveTeam).toHaveBeenCalledWith("t1", "t2");
  });

  it("sizes the teams list with its divider, Ctrl+Alt+Enter and Ctrl+Shift+Enter, and keeps it (T-439)", () => {
    localStorage.removeItem("bc.teams.listWidth");
    const { container, unmount } = render(<TeamsWorkspace teams={teams} selected={null} />);
    const divider = screen.getByRole("separator", { name: "teams.listWidth" });
    fireEvent.keyDown(window, { key: "Enter", ctrlKey: true, altKey: true });
    expect(document.activeElement).toBe(divider);
    fireEvent.keyDown(divider, { key: "ArrowRight" });
    expect(divider.getAttribute("aria-valuenow")).toBe("21");
    expect((container.firstElementChild as HTMLElement).style.getPropertyValue("--bc-teams-list-width")).toBe("21rem");
    unmount();
    render(<TeamsWorkspace teams={teams} selected={null} />);
    expect(screen.getByRole("separator", { name: "teams.listWidth" }).getAttribute("aria-valuenow")).toBe("21"); // kept
    fireEvent.keyDown(window, { key: "Enter", ctrlKey: true, shiftKey: true });
    expect(screen.getByRole("separator", { name: "teams.listWidth" }).getAttribute("aria-valuenow")).toBe("20");
    expect(localStorage.getItem("bc.teams.listWidth")).toBeNull();
  });

  it("archives and restores a channel for team owners, marks archived ones and says they are read only (T-738)", () => {
    const action = vi.fn();
    const owned = [{ id: "t1", name: "Project", isOwner: true, channels: [{ id: "c1", name: "General", isGeneral: true }, { id: "c2", name: "Ideas", archived: true },
      { id: "c3", name: "Plans" }] }];
    const { rerender } = render(<TeamsWorkspace teams={owned} selected={{ teamId: "t1", channelId: "c3" }} onChannelAction={action} />);
    expect(screen.getAllByRole("img", { name: "teams.archivedChannel" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "teams.archiveChannel" }));
    expect(action).toHaveBeenCalledWith({ teamId: "t1", channelId: "c3" }, "archive");
    rerender(<TeamsWorkspace teams={owned} selected={{ teamId: "t1", channelId: "c2" }} onChannelAction={action} />);
    expect(screen.getByRole("status").textContent).toBe("teams.channelIsArchived");
    fireEvent.click(screen.getByRole("button", { name: "teams.unarchiveChannel" }));
    expect(action).toHaveBeenCalledWith({ teamId: "t1", channelId: "c2" }, "restore");
    // Never the first channel, and not for members.
    rerender(<TeamsWorkspace teams={owned} selected={{ teamId: "t1", channelId: "c1" }} onChannelAction={action} />);
    expect(screen.queryByRole("button", { name: "teams.archiveChannel" })).toBeNull();
    rerender(<TeamsWorkspace teams={[{ ...owned[0]!, isOwner: false }]} selected={{ teamId: "t1", channelId: "c3" }} onChannelAction={action} />);
    expect(screen.queryByRole("button", { name: "teams.archiveChannel" })).toBeNull();
  });

  it("shows the channel card while the pointer or focus is on the channel name (T-739)", () => {
    render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c2" }} channelCard={<div role="dialog">card</div>} />);
    const name = screen.getByRole("heading", { name: "Ideas" });
    expect(screen.queryByRole("dialog")).toBeNull();
    fireEvent.mouseEnter(name.parentElement!);
    expect(screen.getByRole("dialog").textContent).toBe("card");
    fireEvent.mouseLeave(name.parentElement!);
    expect(screen.queryByRole("dialog")).toBeNull();
    fireEvent.focus(name);
    expect(screen.getByRole("dialog")).toBeTruthy();
    fireEvent.keyDown(name, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("marks an owner's team that expires in fewer than 30 days (T-741)", () => {
    const soon = new Date(Date.now() + 10 * 24 * 3600 * 1000).toISOString();
    const later = new Date(Date.now() + 90 * 24 * 3600 * 1000).toISOString();
    const { rerender } = render(<TeamsWorkspace teams={[{ ...teams[0]!, isOwner: true, expiresAt: soon }, { id: "t2", name: "Later", isOwner: true, expiresAt: later, channels: [] }]} selected={null} />);
    expect(screen.getAllByRole("img", { name: "teams.expiresOn" })).toHaveLength(1);
    rerender(<TeamsWorkspace teams={[{ ...teams[0]!, isOwner: false, expiresAt: soon }]} selected={null} />);
    expect(screen.queryByRole("img", { name: "teams.expiresOn" })).toBeNull();
  });

  it("marks a channel with a meeting going on (T-326)", () => {
    render(<TeamsWorkspace teams={[{ id: "t1", name: "Project", channels: [{ id: "c1", name: "General", meetingLive: true }, { id: "c2", name: "Ideas" }] }]} selected={null} />);
    expect(screen.getAllByRole("img", { name: "teams.meetingLive" })).toHaveLength(1);
    expect(screen.getByRole("button", { name: /General/ }).querySelector(".bc-channel-live")).not.toBeNull();
  });

  it("distinguishes unavailable data from an empty list", () => {
    render(<TeamsWorkspace teams={[]} selected={null} unavailable />);
    expect(screen.getByRole("heading", { name: "teams.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
  });

  it("expands, filters, and selects channels", () => {
    const select = vi.fn();
    render(<TeamsWorkspace teams={teams} selected={null} onSelect={select} />);
    fireEvent.click(screen.getByRole("button", { name: "Project" }));
    expect(screen.queryByRole("button", { name: "Ideas" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "teams.search" }), { target: { value: "ideas" } });
    expect(screen.queryByRole("button", { name: "General" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Ideas" }));
    expect(select).toHaveBeenCalledWith({ teamId: "t1", channelId: "c2" });
  });
});

describe("teams workspace actions", () => {
  const teams = [
    { id: "t1", name: "Project", canEditChannels: true, canDeleteChannels: true, channels: [{ id: "c1", name: "General", isGeneral: true }, { id: "c2", name: "Ideas", description: "Brainstorm" }] },
    { id: "t2", name: "Readers", canEditChannels: false, canDeleteChannels: false, channels: [{ id: "c3", name: "News", isGeneral: true }] },
  ];

  it("offers adding channels only where allowed and managing every team", () => {
    const onTeamAction = vi.fn();
    render(<TeamsWorkspace teams={teams} selected={null} onTeamAction={onTeamAction} actions={<button type="button">teams.create</button>} />);
    expect(screen.getByRole("button", { name: "teams.create" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.addChannelTo" }));
    expect(onTeamAction).toHaveBeenLastCalledWith("t1", "addChannel");
    expect(screen.getAllByRole("button", { name: "teams.addChannelTo" })).toHaveLength(1);
    fireEvent.click(screen.getAllByRole("button", { name: "teams.manage" })[1]!);
    expect(onTeamAction).toHaveBeenLastCalledWith("t2", "manage");
  });

  it("edits any channel it may, deletes all but the first one, and shows the description", () => {
    const onChannelAction = vi.fn();
    const { rerender } = render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c1" }} onChannelAction={onChannelAction} />);
    expect(screen.getByRole("button", { name: "teams.editChannel" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.deleteChannel" })).toBeNull();
    rerender(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c2" }} onChannelAction={onChannelAction} />);
    expect(screen.getByText("Brainstorm")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.deleteChannel" }));
    expect(onChannelAction).toHaveBeenCalledWith({ teamId: "t1", channelId: "c2" }, "delete");
    rerender(<TeamsWorkspace teams={teams} selected={{ teamId: "t2", channelId: "c3" }} onChannelAction={onChannelAction} />);
    expect(screen.queryByRole("button", { name: "teams.editChannel" })).toBeNull();    // T-590: any channel's link can be copied.
    fireEvent.click(screen.getByRole("button", { name: "teams.copyChannelLink" }));
    expect(onChannelAction).toHaveBeenCalledWith({ teamId: "t2", channelId: "c3" }, "copyLink");
  });

  it("lists archived teams last under their own heading and marks their channels read only", () => {
    const withArchived = [{ id: "old", name: "Old", archived: true, channels: [{ id: "o1", name: "Past", isGeneral: true }] }, ...teams];
    render(<TeamsWorkspace teams={withArchived} selected={{ teamId: "old", channelId: "o1" }} />);
    const headings = screen.getAllByRole("button", { expanded: true }).map((button) => button.textContent!.replace(button.querySelector(".bc-team-avatar")!.textContent!, ""));
    expect(headings).toEqual(["Project", "Readers", "Oldteams.archivedBadge"]);
    expect(screen.getByText("teams.archivedSection")).toBeTruthy();
    expect(screen.getByRole("status").textContent).toBe("teams.archivedNotice");
  });

  it("moves a team whose channels are all hidden to its own section below my teams, where its channels show (T-594)", () => {
    const onChannelAction = vi.fn();
    const mine = [
      { id: "t1", name: "Archive work", channels: [{ id: "c1", name: "General", isGeneral: true, hidden: true }, { id: "c2", name: "Old", hidden: true }] },
      { id: "t2", name: "Readers", channels: [{ id: "c3", name: "News", isGeneral: true }] },
    ];
    const { container } = render(<TeamsWorkspace teams={mine} selected={{ teamId: "t1", channelId: "c1" }} onChannelAction={onChannelAction} onTeamAction={vi.fn()} />);
    const order = Array.from(container.querySelectorAll(".bc-teams-section, .bc-team-heading strong")).map((node) => node.textContent);
    expect(order).toEqual(["teams.groups", "Readers", "teams.hiddenSection", "Archive work"]);
    expect(screen.getByRole("button", { name: /Old/ })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.showHidden" })).toBeNull();
    // The first channel can be shown again (and hidden) like any other.
    fireEvent.click(screen.getByRole("button", { name: "teams.showChannel" }));
    expect(onChannelAction).toHaveBeenLastCalledWith({ teamId: "t1", channelId: "c1" }, "show");
  });

  it("lists pinned channels first, keeps hidden ones behind a toggle, and offers pin, hide and order", () => {
    const onChannelAction = vi.fn();
    const onTeamAction = vi.fn();
    const mine = [
      { id: "t1", name: "Project", channels: [{ id: "c1", name: "General", isGeneral: true }, { id: "c2", name: "Ideas", hidden: true }, { id: "c3", name: "Plans", pinnedOrder: 0 }] },
      { id: "t2", name: "Readers", channels: [{ id: "c4", name: "News", isGeneral: true, pinnedOrder: 1 }] },
    ];
    render(<TeamsWorkspace teams={mine} selected={{ teamId: "t1", channelId: "c3" }} onChannelAction={onChannelAction} onTeamAction={onTeamAction} />);
    const pinned = screen.getByRole("list", { name: "teams.pinnedSection" });
    expect(Array.from(pinned.querySelectorAll("button")).map((button) => button.textContent)).toEqual(["Plans · Project", "News · Readers"]);
    expect(screen.queryByRole("button", { name: /^#Ideas/ })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.showHidden" }));
    expect(screen.getByRole("button", { name: /Ideas/ })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.unpinChannel" }));
    expect(onChannelAction).toHaveBeenLastCalledWith({ teamId: "t1", channelId: "c3" }, "unpin");
    fireEvent.click(screen.getByRole("button", { name: "teams.hideChannel" }));
    expect(onChannelAction).toHaveBeenLastCalledWith({ teamId: "t1", channelId: "c3" }, "hide");
    expect(screen.queryByRole("button", { name: "teams.moveUp" })).not.toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.moveDown" }));
    expect(onTeamAction).toHaveBeenLastCalledWith("t1", "moveDown");
    fireEvent.click(screen.getByRole("button", { name: "teams.moveUp" }));
    expect(onTeamAction).toHaveBeenLastCalledWith("t2", "moveUp");
  });

  it("moves a pinned channel dragged onto another (T-075)", () => {
    const onMovePinned = vi.fn();
    const teams = [{ id: "t1", name: "Alpha", channels: [{ id: "c1", name: "General" }, { id: "c2", name: "Plans", pinnedOrder: 0 }, { id: "c3", name: "News", pinnedOrder: 1 }] }];
    render(<TeamsWorkspace teams={teams} selected={null} onMovePinned={onMovePinned} />);
    const items = Array.from(screen.getByRole("list", { name: "teams.pinnedSection" }).querySelectorAll("li"));
    const data = new Map<string, string>();
    const dataTransfer = { setData: (type: string, value: string) => data.set(type, value), getData: (type: string) => data.get(type) ?? "",
      get types() { return [...data.keys()]; }, effectAllowed: "" };
    fireEvent.dragStart(items[1]!, { dataTransfer });
    fireEvent.dragOver(items[0]!, { dataTransfer });
    fireEvent.drop(items[0]!, { dataTransfer });
    expect(onMovePinned).toHaveBeenCalledWith("c3", "c2");
  });

  it("moves a team dragged onto another (T-075)", () => {
    const onMoveTeam = vi.fn();
    const teams = [
      { id: "t1", name: "Alpha", channels: [{ id: "c1", name: "General" }] },
      { id: "t2", name: "Beta", channels: [{ id: "c2", name: "General" }] },
      { id: "t3", name: "Old", archived: true, channels: [{ id: "c3", name: "General" }] },
    ];
    const { container } = render(<TeamsWorkspace teams={teams} selected={null} onMoveTeam={onMoveTeam} />);
    const groups = Array.from(container.querySelectorAll(".bc-team-group"));
    expect(groups.map((group) => group.getAttribute("draggable"))).toEqual(["true", "true", null]);
    const data = new Map<string, string>();
    const dataTransfer = { setData: (type: string, value: string) => data.set(type, value), getData: (type: string) => data.get(type) ?? "",
      get types() { return [...data.keys()]; }, effectAllowed: "" };
    fireEvent.dragStart(groups[1]!, { dataTransfer });
    fireEvent.dragOver(groups[0]!, { dataTransfer });
    expect(groups[0]!.className).toContain("is-drop-target");
    fireEvent.drop(groups[0]!, { dataTransfer });
    expect(onMoveTeam).toHaveBeenCalledWith("t2", "t1");
  });

  it("lets only a private channel's owners edit it, and its owners or team owners delete it", () => {
    const onChannelAction = vi.fn();
    const make = (channelOwner: boolean, isOwner: boolean) => [{ id: "t1", name: "Project", canEditChannels: true, canDeleteChannels: true, isOwner,
      channels: [{ id: "c1", name: "General", isGeneral: true }, { id: "p1", name: "Secret", isPrivate: true, channelOwner }] }];
    const { rerender } = render(<TeamsWorkspace teams={make(false, false)} selected={{ teamId: "t1", channelId: "p1" }} onChannelAction={onChannelAction} />);
    expect(screen.getByRole("img", { name: "teams.privateChannel" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.editChannel" })).toBeNull();
    expect(screen.queryByRole("button", { name: "teams.deleteChannel" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.channelPeople" }));
    expect(onChannelAction).toHaveBeenCalledWith({ teamId: "t1", channelId: "p1" }, "members");
    rerender(<TeamsWorkspace teams={make(false, true)} selected={{ teamId: "t1", channelId: "p1" }} onChannelAction={onChannelAction} />);
    expect(screen.queryByRole("button", { name: "teams.editChannel" })).toBeNull();
    expect(screen.getByRole("button", { name: "teams.deleteChannel" })).toBeTruthy();
    rerender(<TeamsWorkspace teams={make(true, false)} selected={{ teamId: "t1", channelId: "p1" }} onChannelAction={onChannelAction} />);
    expect(screen.getByRole("button", { name: "teams.editChannel" })).toBeTruthy();
  });

  it("shows a team's image when it has one", async () => {
    const { container } = render(<TeamsWorkspace teams={[{ id: "t1", name: "Project", imageKey: "k1", channels: [{ id: "c1", name: "General", isGeneral: true }] }]} selected={null} />);
    await vi.waitFor(() => expect(container.querySelector(".bc-team-avatar img")?.getAttribute("src")).toBe("blob:team"));
    expect(teamImageUrl).toHaveBeenCalledWith("t1");
  });

  it("gives a team without an image its letters in a tone of its own (T-953)", () => {
    const { container } = render(<TeamsWorkspace teams={[{ id: "t1", name: "Kho Miền Bắc", channels: [{ id: "c1", name: "General", isGeneral: true }] }]} selected={null} />);
    const avatar = container.querySelector(".bc-team-avatar")!;
    expect(avatar.textContent).toBe("KB");
    expect(avatar.getAttribute("data-tone")).toMatch(/^[0-5]$/);
  });

  it("marks channels with something new and with a mention, on the closed team too, but not the open channel (T-954)", () => {
    const channel = (id: string, more: object) => ({ id, name: id, ...more });
    const teams = [{ id: "t1", name: "Kho", channels: [channel("plain", {}), channel("news", { unread: true }), channel("named", { unread: true, mentioned: true }), channel("open", { unread: true })] }];
    const { container } = render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "open" }} />);
    const marks = () => [...container.querySelectorAll(".bc-channel-list button")].map((row) => [row.classList.contains("is-unread"), row.querySelector(".bc-channel-unread, .bc-channel-mention")?.getAttribute("aria-label") ?? null]);
    expect(marks()).toEqual([[false, null], [true, "teams.unreadMark"], [true, "teams.mentionedMark"], [false, null]]);
    expect(container.querySelector(".bc-team-heading .bc-channel-mention")).toBeNull();
    fireEvent.click(container.querySelector(".bc-team-heading")!);
    expect(container.querySelector(".bc-team-heading .bc-channel-mention")).toBeTruthy();
  });

  it("goes to the channel when a followed post in the selected channel is opened on a phone (T-955)", () => {
    const { container } = render(<TeamsWorkspace teams={[{ id: "t1", name: "Kho", channels: [{ id: "c1", name: "Chung" }] }]} selected={{ teamId: "t1", channelId: "c1" }}
      followed={(showChannel) => <button type="button" onClick={showChannel}>followed post</button>} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.back" }));
    expect(container.querySelector(".bc-teams-detail-open")).toBeNull();
    fireEvent.click(screen.getByText("followed post"));
    expect(container.querySelector(".bc-teams-detail-open")).toBeTruthy();
  });

  it("shows a panel in place of the channel", () => {
    render(<TeamsWorkspace teams={teams} selected={{ teamId: "t1", channelId: "c2" }} panel={<p>form here</p>} />);
    expect(screen.getByText("form here")).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "Ideas" })).toBeNull();
  });
});
