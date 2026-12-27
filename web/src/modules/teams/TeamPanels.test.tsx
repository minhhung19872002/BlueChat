import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { TeamRole, TeamVisibility, type Team } from "../../api/types";
import { ChannelMembersPanel, ChannelNotificationsPanel, ChannelPanel, CreateTeamPanel, JoinTeamPanel, ModerationPanel, TagsSection, TeamLinkPanel, TeamManagePanel } from "./TeamPanels";

vi.mock("../../api/client", () => ({
  ApiError: class ApiError extends Error {
    constructor(public readonly status: number, public readonly code: string, public readonly title: string) { super(code); }
  },
}));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../chat/emojiImage", () => ({ emojiImage: vi.fn() }));
afterEach(cleanup);

const team: Team = {
  id: "t1", name: "Project", description: null, visibility: TeamVisibility.Private, myRole: TeamRole.Owner,
  settings: { membersCanCreateUpdateChannels: true, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true, membersCanManageTags: true, membersCanMentionTeam: false, membersCanMentionChannel: false, membersCanManageTabs: true },
  channels: [{ id: "c1", name: "General", description: null, isGeneral: true, sortOrder: 0, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }],
  archived: false,
};
const members = [
  { userId: "me", displayName: "Me", email: null, role: TeamRole.Owner },
  { userId: "u2", displayName: "Lan", email: null, role: TeamRole.Member },
];

describe("team panels", () => {
  it("starts from a template, shows its channels and takes its visibility", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    const templates = [
      { id: "b1", name: "Project", description: "Plan the work", visibility: TeamVisibility.Private, channels: [{ name: "Plan", description: "Milestones" }], builtIn: true },
      { id: "o1", name: "Clinic", description: null, visibility: TeamVisibility.Public, channels: [{ name: "Bookings", description: null }, { name: "Stock", description: null }], builtIn: false },
    ];
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={onCreate} onClose={vi.fn()} templates={templates} />);
    fireEvent.click(screen.getByRole("radio", { name: "teams.fromTemplate" }));
    expect(screen.getByText("Plan the work")).toBeTruthy();
    fireEvent.change(screen.getByRole("combobox", { name: "teams.template" }), { target: { value: "o1" } });
    expect(screen.getByText("Stock")).toBeTruthy();
    expect((screen.getByRole("radio", { name: /teams.public/ }) as HTMLInputElement).checked).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.name" }), { target: { value: "Clinic 2" } });
    fireEvent.click(screen.getByRole("button", { name: "teams.createAction" }));
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith(expect.objectContaining({ name: "Clinic 2", visibility: TeamVisibility.Public, templateId: "o1" })));
  });

  it("creates a private team by default with the first channel and trimmed values", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={onCreate} onClose={vi.fn()} />);
    const create = screen.getByRole("button", { name: "teams.createAction" });
    expect((create as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.name" }), { target: { value: "  Sales  " } });
    expect((screen.getByRole("radio", { name: /teams.private/ }) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("radio", { name: /teams.public/ }));
    fireEvent.click(create);
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith({
      name: "Sales", description: null, visibility: TeamVisibility.Public, firstChannelName: "teams.firstChannelDefault", memberIds: [], templateId: null,
    }));
  });

  it("copies a team the user owns with the chosen parts", async () => {
    const onCopy = vi.fn().mockResolvedValue(undefined);
    const onCreate = vi.fn();
    render(<CreateTeamPanel search={vi.fn().mockResolvedValue([])} onCreate={onCreate} onClose={vi.fn()} ownedTeams={[{ id: "t1", name: "Template" }]} onCopy={onCopy} />);
    fireEvent.click(screen.getByRole("radio", { name: "teams.fromTeam" }));
    expect(screen.queryByRole("textbox", { name: "teams.firstChannel" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "teams.name" }), { target: { value: "Copy" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.copyMembers" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.copySettings" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.createAction" }));
    await waitFor(() => expect(onCopy).toHaveBeenCalledWith("t1", { name: "Copy", description: null, visibility: TeamVisibility.Private,
      copyChannels: true, copySettings: false, copyMembers: true }));
    expect(onCreate).not.toHaveBeenCalled();
  });

  it("joins a public team found by name and shows a failure", async () => {
    const onJoin = vi.fn().mockRejectedValue(new Error("x"));
    render(<JoinTeamPanel search={vi.fn().mockResolvedValue([{ id: "p1", name: "Readers", description: "Books", memberCount: 3 }])} onJoin={onJoin} onClose={vi.fn()} />);
    fireEvent.click(await screen.findByRole("button", { name: "teams.joinTeam" }));
    expect(onJoin).toHaveBeenCalledWith("p1");
    expect(await screen.findByRole("alert")).toBeTruthy();
  });

  it("asks to join a private team found with Discover private teams (T-812)", async () => {
    const onJoin = vi.fn();
    const onRequest = vi.fn().mockResolvedValue("Board");
    render(<JoinTeamPanel search={vi.fn().mockResolvedValue([{ id: "p2", name: "Board", description: null, memberCount: 4, private: true }])}
      onJoin={onJoin} onRequest={onRequest} onClose={vi.fn()} />);
    expect(await screen.findByText(/teams.privateTeam/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.joinTeam" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.requestTeam" }));
    await waitFor(() => expect(onRequest).toHaveBeenCalledWith("p2"));
    expect(await screen.findByText("teams.codeRequested")).toBeTruthy();
    expect(onJoin).not.toHaveBeenCalled();
  });

  it("joins with a team code and lets owners make, reset and remove the code", async () => {
    const onJoinWithCode = vi.fn().mockResolvedValue(undefined);
    render(<JoinTeamPanel search={vi.fn().mockResolvedValue([])} onJoin={vi.fn()} onJoinWithCode={onJoinWithCode} onClose={vi.fn()} />);
    const join = screen.getByRole("button", { name: "teams.joinWithCode" });
    fireEvent.change(screen.getByRole("textbox", { name: "teams.codeInput" }), { target: { value: "abc" } });
    expect((join as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.codeInput" }), { target: { value: " abcd-efgh " } });
    fireEvent.click(join);
    await waitFor(() => expect(onJoinWithCode).toHaveBeenCalledWith("abcd-efgh"));
    cleanup();

    // A private team's code asks its owners (T-056): the panel says so.
    render(<JoinTeamPanel search={vi.fn().mockResolvedValue([])} onJoin={vi.fn()} onJoinWithCode={vi.fn().mockResolvedValue("Board")} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.codeInput" }), { target: { value: "abcdefgh" } });
    fireEvent.click(screen.getByRole("button", { name: "teams.joinWithCode" }));
    expect((await screen.findByRole("status")).textContent).toBe("teams.codeRequested");
    cleanup();

    const onCode = vi.fn().mockResolvedValue(undefined);
    const props = { members, currentUserId: "me", deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(),
      onRole: vi.fn(), onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), onCode };
    const { rerender } = render(<TeamManagePanel team={team} {...props} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.generateCode" }));
    await waitFor(() => expect(onCode).toHaveBeenCalledWith(true));
    rerender(<TeamManagePanel team={{ ...team, joinCode: "ABCD2345" }} {...props} />);
    expect(screen.getByText("ABCD2345")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.removeCode" }));
    await waitFor(() => expect(onCode).toHaveBeenCalledWith(false));
    rerender(<TeamManagePanel team={{ ...team, myRole: 1, joinCode: null }} {...props} />);
    expect(screen.queryByRole("button", { name: "teams.generateCode" })).toBeNull();
  });

  it("shows when the team expires and renews it now (T-741)", async () => {
    const onRenew = vi.fn().mockResolvedValue(undefined);
    render(<TeamManagePanel team={{ ...team, expiresAt: "2027-01-10T00:00:00Z" }} members={members} currentUserId="me" deleted={[]} search={vi.fn().mockResolvedValue([])}
      onRename={vi.fn()} onSettings={vi.fn()} onAdd={vi.fn()} onRole={vi.fn()} onRemove={vi.fn()} onRestore={vi.fn()} onRenew={onRenew} onLeave={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByRole("region", { name: "teams.expiration" }).textContent).toContain("teams.expiresOn");
    fireEvent.click(screen.getByRole("button", { name: "teams.renewNow" }));
    await waitFor(() => expect(onRenew).toHaveBeenCalled());
  });

  it("lists archived channels in Manage team and restores them (T-738)", async () => {
    const onUnarchive = vi.fn().mockResolvedValue(undefined);
    const archivedTeam = { ...team, channels: [...team.channels, { ...team.channels[0]!, id: "c2", name: "Old", isGeneral: false, archived: true }] };
    render(<TeamManagePanel team={archivedTeam} members={members} currentUserId="me" deleted={[]} search={vi.fn().mockResolvedValue([])} onRename={vi.fn()}
      onSettings={vi.fn()} onAdd={vi.fn()} onRole={vi.fn()} onRemove={vi.fn()} onRestore={vi.fn()} onUnarchive={onUnarchive} onLeave={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByRole("heading", { name: "teams.archivedChannels" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.unarchiveChannel" }));
    await waitFor(() => expect(onUnarchive).toHaveBeenCalledWith("c2"));
  });

  it("lets owners add a guest by e-mail, and nobody leave an org-wide team (T-240, T-053)", async () => {
    const onInviteGuest = vi.fn().mockResolvedValue(undefined);
    const props = { members, deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(), onRole: vi.fn(),
      onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), onInviteGuest };
    const { rerender } = render(<TeamManagePanel team={team} currentUserId="me" {...props} />);
    fireEvent.change(screen.getByLabelText("teams.guestEmail"), { target: { value: " lan@doitac.vn " } });
    fireEvent.change(screen.getByLabelText("teams.guestName"), { target: { value: "Lan" } });
    fireEvent.click(screen.getByRole("button", { name: "teams.addGuestButton" }));
    await waitFor(() => expect(onInviteGuest).toHaveBeenCalledWith("lan@doitac.vn", "Lan"));
    expect(screen.getByRole("button", { name: "teams.leave" })).toBeTruthy();
    rerender(<TeamManagePanel team={{ ...team, visibility: TeamVisibility.OrgWide }} currentUserId="me" {...props} />);
    expect(screen.queryByLabelText("teams.guestEmail")).toBeNull();
    expect(screen.queryByRole("button", { name: "teams.leave" })).toBeNull();
  });

  it("leaves people, name and privacy to the directory group of its team (D156)", () => {
    const props = { members, deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(), onRole: vi.fn(),
      onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), onInviteGuest: vi.fn(), onCode: vi.fn(), onDelete: vi.fn(), onArchive: vi.fn() };
    render(<TeamManagePanel team={{ ...team, managedByGroup: true }} currentUserId="me" {...props} />);
    expect(screen.getByText("teams.managedByGroup")).toBeTruthy();
    expect(screen.getByLabelText("teams.name")).toHaveProperty("readOnly", true);
    for (const name of ["teams.removeMember", "teams.makeOwner", "teams.addMembers", "teams.generateCode", "teams.leave", "teams.deleteTeam"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
    expect(screen.getByRole("button", { name: "teams.save" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "teams.archive" })).toBeTruthy();
  });

  it("lets owners pick one of the built-in avatars as the team image (T-064)", async () => {
    const onAvatar = vi.fn().mockResolvedValue(undefined);
    const props = { members, deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(), onRole: vi.fn(),
      onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), onImage: vi.fn(), onAvatar };
    render(<TeamManagePanel team={{ ...team, imageKey: "avatar:3" }} currentUserId="me" {...props} />);
    const choices = screen.getByRole("group", { name: "teams.avatars" }).querySelectorAll("button");
    expect(choices).toHaveLength(12);
    expect(choices[2]!.getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(choices[6]!);
    await waitFor(() => expect(onAvatar).toHaveBeenCalledWith(7));
  });

  it("lets team owners accept or decline invites to shared channels", async () => {
    const onAnswerInvite = vi.fn().mockResolvedValue(undefined);
    const channelInvites = [{ teamId: "p1", teamName: "Parent", channelId: "c9", channelName: "Joint", invitedByName: "Lan", expiresAt: "2026-12-14T00:00:00Z" }];
    const props = { members, deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(), onRole: vi.fn(),
      onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), channelInvites, onAnswerInvite };
    const { rerender } = render(<TeamManagePanel team={team} currentUserId="me" {...props} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.acceptInvite" }));
    await waitFor(() => expect(onAnswerInvite).toHaveBeenCalledWith("c9", true));
    fireEvent.click(screen.getByRole("button", { name: "teams.declineInvite" }));
    await waitFor(() => expect(onAnswerInvite).toHaveBeenCalledWith("c9", false));
    rerender(<TeamManagePanel team={{ ...team, myRole: 1 }} currentUserId="me" {...props} />);
    expect(screen.queryByText("teams.channelInvites")).toBeNull();
  });

  it("shows owners the requests to accept or decline and lets members ask", async () => {
    const onAnswer = vi.fn().mockResolvedValue(undefined);
    const onRequest = vi.fn().mockResolvedValue(undefined);
    const requests = [{ userId: "u9", displayName: "Hoa", email: null, requestedBy: "u2", requestedByName: "Lan", requestedAt: "2026-11-29T00:00:00Z" }];
    const props = { members, deleted: [], search: vi.fn().mockResolvedValue([{ userId: "u7", displayName: "Tú", email: null, isGuest: false }]), onRename: vi.fn(),
      onSettings: vi.fn(), onAdd: vi.fn(), onRole: vi.fn(), onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), requests, onAnswer, onRequest };
    const { rerender } = render(<TeamManagePanel team={team} currentUserId="me" {...props} />);
    expect(screen.getByText("teams.pendingRequests")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.acceptRequest" }));
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith("u9", true));
    fireEvent.click(screen.getByRole("button", { name: "teams.denyRequest" }));
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith("u9", false));
    expect(screen.queryByText("teams.askToAdd")).toBeNull();

    rerender(<TeamManagePanel team={{ ...team, myRole: 1 }} currentUserId="u2" {...props} />);
    expect(screen.getByText("teams.yourRequests")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "teams.acceptRequest" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "Tú" } });
    fireEvent.click(await screen.findByRole("button", { name: /Tú/ }));
    fireEvent.click(screen.getByRole("button", { name: "teams.sendRequest" }));
    await waitFor(() => expect(onRequest).toHaveBeenCalledWith(["u7"]));
  });

  it("creates a private channel with chosen team members, or only private when standard is not allowed", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    const { rerender } = render(<ChannelPanel title="teams.newChannel" allowPrivate teamMembers={members} onSave={onSave} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.channelName" }), { target: { value: "Secret" } });
    expect(screen.queryByRole("checkbox", { name: "Lan" })).toBeNull();
    fireEvent.click(screen.getByRole("radio", { name: /teams.privateChannel/ }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Lan" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("Secret", null, 1, ["u2"], null));
    rerender(<ChannelPanel key="only" title="teams.newChannel" allowStandard={false} allowPrivate teamMembers={members} onSave={onSave} onClose={vi.fn()} />);
    expect(screen.queryByRole("radio", { name: /teams.standardChannel/ })).toBeNull();
  });

  it("lets a private channel's owners add team members, change roles and remove people; anyone leaves", async () => {
    const handlers = { onAdd: vi.fn().mockResolvedValue(undefined), onRole: vi.fn().mockResolvedValue(undefined), onRemove: vi.fn().mockResolvedValue(undefined), onClose: vi.fn() };
    const people = [{ userId: "me", displayName: "Me", email: null, role: 0 }, { userId: "u2", displayName: "Lan", email: null, role: 1 }];
    const team3 = [...members, { userId: "u3", displayName: "Hoa", email: null, role: 1 }];
    const { rerender } = render(<ChannelMembersPanel channelName="Secret" members={people} teamMembers={team3} currentUserId="me" {...handlers} />);
    fireEvent.click(screen.getByRole("checkbox", { name: "Hoa" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.addMembers" }));
    await waitFor(() => expect(handlers.onAdd).toHaveBeenCalledWith(["u3"]));
    fireEvent.click(screen.getByRole("button", { name: "teams.makeChannelOwner" }));
    await waitFor(() => expect(handlers.onRole).toHaveBeenCalledWith("u2", 0));
    fireEvent.click(screen.getByRole("button", { name: "teams.removeFromChannel" }));
    await waitFor(() => expect(handlers.onRemove).toHaveBeenCalledWith("u2"));
    rerender(<ChannelMembersPanel channelName="Secret" members={people} teamMembers={team3} currentUserId="u2" {...handlers} />);
    expect(screen.queryByRole("button", { name: "teams.makeChannelOwner" })).toBeNull();
    expect(screen.queryByRole("checkbox")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.leaveChannel" }));
    await waitFor(() => expect(handlers.onRemove).toHaveBeenLastCalledWith("u2"));
  });

  it("turns moderation on with who starts posts, replies, apps and moderators", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    render(<ModerationPanel channelName="News" moderation={{ enabled: false, everyoneExceptGuestsCanPost: false, membersCanReply: true, moderators: [], youModerate: true }}
      teamMembers={members} onSave={onSave} onClose={vi.fn()} />);
    expect(screen.queryByRole("radio")).toBeNull();
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.moderationOn" }));
    expect(screen.queryByRole("checkbox", { name: "Me" })).toBeNull();
    fireEvent.click(screen.getByRole("checkbox", { name: "Lan" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.membersCanReply" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.connectorsCanPost" }));
    // "Allow members to pin channel messages" (T-736).
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.membersCanPin" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith({ enabled: true, everyoneExceptGuestsCanPost: false, membersCanReply: false, moderators: ["u2"],
      botsCanPost: true, connectorsCanPost: false, membersCanPin: true }));
  });

  it("lists tags with their people and lets those allowed add, change and delete them", async () => {
    const handlers = { onCreate: vi.fn().mockResolvedValue(undefined), onUpdate: vi.fn().mockResolvedValue(undefined), onDelete: vi.fn().mockResolvedValue(undefined) };
    const tags = [{ id: "g1", name: "Night", description: "After ten", members: [members[1]!] }];
    const { rerender } = render(<TagsSection tags={tags} members={members} canManage {...handlers} />);
    expect(screen.getByText("@Night")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.newTag" }));
    fireEvent.change(screen.getByRole("textbox", { name: "teams.tagName" }), { target: { value: " Day " } });
    fireEvent.change(screen.getByRole("textbox", { name: "teams.tagDescription" }), { target: { value: " On call by day " } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Me" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(handlers.onCreate).toHaveBeenCalledWith("Day", ["me"], "On call by day"));
    fireEvent.click(screen.getByRole("button", { name: "teams.editTagNamed" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Me" }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(handlers.onUpdate).toHaveBeenCalledWith("g1", "Night", ["u2", "me"], "After ten"));
    fireEvent.click(screen.getByRole("button", { name: "teams.deleteTag" }));
    await waitFor(() => expect(handlers.onDelete).toHaveBeenCalledWith("g1"));
    rerender(<TagsSection tags={tags} members={members} canManage={false} {...handlers} />);
    expect(screen.queryByRole("button", { name: "teams.newTag" })).toBeNull();
  });

  it("creates a shared channel with people from the organisation", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    const search = vi.fn().mockResolvedValue([{ userId: "x9", displayName: "Khánh", email: null, isGuest: false }]);
    render(<ChannelPanel title="teams.newChannel" allowPrivate allowShared search={search} teamMembers={members} onSave={onSave} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.channelName" }), { target: { value: "Joint" } });
    fireEvent.click(screen.getByRole("radio", { name: /teams.sharedChannel/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "people.search" }), { target: { value: "Kh" } });
    fireEvent.click(await screen.findByRole("button", { name: /Khánh/ }));
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("Joint", null, 2, ["x9"], null));
  });

  it("shares a shared channel with a team the user owns and stops sharing", async () => {
    const onShare = vi.fn().mockResolvedValue(undefined);
    const onUnshare = vi.fn().mockResolvedValue(undefined);
    const people = [{ userId: "me", displayName: "Me", email: null, role: 0 }];
    render(<ChannelMembersPanel channelName="Joint" members={people} teamMembers={members} currentUserId="me" onAdd={vi.fn()} onRole={vi.fn()} onRemove={vi.fn()}
      onClose={vi.fn()} search={vi.fn().mockResolvedValue([])} shares={[{ teamId: "t2", teamName: "Sales", memberCount: 4, status: 0, expiresAt: null }]}
      ownedTeams={[{ id: "t2", name: "Sales" }, { id: "t3", name: "Ops" }]} onShare={onShare} onUnshare={onUnshare} />);
    fireEvent.change(screen.getByRole("combobox", { name: "teams.shareWithTeam" }), { target: { value: "t3" } });
    fireEvent.click(screen.getByRole("button", { name: "teams.share" }));
    await waitFor(() => expect(onShare).toHaveBeenCalledWith("t3"));
    fireEvent.click(screen.getByRole("button", { name: "teams.unshareWith" }));
    await waitFor(() => expect(onUnshare).toHaveBeenCalledWith("t2"));
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("invites another owner's team and approves what it accepted", async () => {
    const onShare = vi.fn().mockResolvedValue(undefined);
    const onApprove = vi.fn().mockResolvedValue(undefined);
    const onFindTeams = vi.fn().mockResolvedValue([{ id: "t9", name: "Finance" }]);
    const search = vi.fn().mockResolvedValue([{ userId: "o9", displayName: "Oanh", email: null, isGuest: false }]);
    const people = [{ userId: "me", displayName: "Me", email: null, role: 0 }];
    render(<ChannelMembersPanel channelName="Joint" members={people} teamMembers={members} currentUserId="me" onAdd={vi.fn()} onRole={vi.fn()} onRemove={vi.fn()}
      onClose={vi.fn()} search={search} shares={[{ teamId: "t4", teamName: "Legal", memberCount: 2, status: 2, expiresAt: "2026-12-14T00:00:00Z" }]}
      onShare={onShare} onApprove={onApprove} onFindTeams={onFindTeams} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.approveShare" }));
    await waitFor(() => expect(onApprove).toHaveBeenCalledWith("t4", true));
    const pickers = screen.getAllByRole("textbox", { name: "people.search" });
    fireEvent.change(pickers[pickers.length - 1]!, { target: { value: "Oa" } });
    fireEvent.click(await screen.findByRole("button", { name: /Oanh/ }));
    await waitFor(() => expect(onFindTeams).toHaveBeenCalledWith("o9"));
    fireEvent.click(await screen.findByRole("button", { name: "teams.inviteTeamNamed" }));
    await waitFor(() => expect(onShare).toHaveBeenCalledWith("t9"));
  });

  it("changes a channel's notifications", async () => {
    const onChange = vi.fn().mockResolvedValue(undefined);
    render(<ChannelNotificationsPanel channelName="News" notifications={{ newPosts: false, banner: true, includeThreadReplies: false }} onChange={onChange} onClose={vi.fn()} />);
    expect(screen.getByRole<HTMLInputElement>("radio", { name: "teams.notifyMentionsReplies" }).checked).toBe(true);
    fireEvent.click(screen.getByRole("radio", { name: "teams.notifyNewPosts" }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith({ notifyNewPosts: true, muted: false }));
    fireEvent.click(screen.getByRole("radio", { name: "teams.notifyFeedOnly" }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith({ notifyBanner: false }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.notifyTagMentions" }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith({ notifyTagMentions: false }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.followNewPosts" }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith({ followNewPosts: true })); // T-981
    fireEvent.click(screen.getByRole("radio", { name: "teams.notifyMute" }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith({ muted: true }));
  });

  it("shows a muted channel as muted, with its other settings off (T-524)", () => {
    render(<ChannelNotificationsPanel channelName="News" notifications={{ newPosts: false, banner: true, includeThreadReplies: false, muted: true, tagMentions: true }}
      onChange={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByRole<HTMLInputElement>("radio", { name: "teams.notifyMute" }).checked).toBe(true);
    expect(screen.getByRole<HTMLInputElement>("checkbox", { name: "teams.notifyTagMentions" }).disabled).toBe(true);
    expect(screen.getByRole<HTMLInputElement>("checkbox", { name: "teams.followNewPosts" }).disabled).toBe(true);
    expect(screen.getByText("teams.notifyMuteHint")).toBeTruthy();
  });

  it("saves a channel name and description", async () => {
    const onSave = vi.fn().mockResolvedValue(undefined);
    render(<ChannelPanel title="teams.newChannel" onSave={onSave} onClose={vi.fn()} />);
    fireEvent.change(screen.getByRole("textbox", { name: "teams.channelName" }), { target: { value: " Plans " } });
    fireEvent.click(screen.getByRole("button", { name: "teams.save" }));
    await waitFor(() => expect(onSave).toHaveBeenCalledWith("Plans", null, 0, [], null));
  });

  it("lets owners change permissions, roles, members and restore channels; members only look and leave", async () => {
    const handlers = {
      onRename: vi.fn(), onSettings: vi.fn().mockResolvedValue(undefined), onAdd: vi.fn(), onRole: vi.fn().mockResolvedValue(undefined),
      onRemove: vi.fn().mockResolvedValue(undefined), onRestore: vi.fn().mockResolvedValue(undefined), onLeave: vi.fn().mockResolvedValue(undefined), onClose: vi.fn(),
    };
    const deleted = [{ id: "d1", name: "Old", deletedAt: "2026-11-20T00:00:00Z", restoreUntil: "2026-12-20T00:00:00Z" }];
    const search = vi.fn().mockResolvedValue([]);
    const { rerender } = render(<TeamManagePanel team={team} members={members} currentUserId="me" deleted={deleted} search={search} {...handlers} />);
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.membersCanCreate" }));
    await waitFor(() => expect(handlers.onSettings).toHaveBeenCalledWith({ membersCanCreateUpdateChannels: false, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true, membersCanManageTags: true, membersCanMentionTeam: false, membersCanMentionChannel: false, membersCanManageTabs: true }));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.membersCanDeleteMessages" }));
    await waitFor(() => expect(handlers.onSettings).toHaveBeenLastCalledWith(expect.objectContaining({ membersCanDeleteMessages: false })));
    fireEvent.click(screen.getByRole("checkbox", { name: "teams.membersCanAddRemoveApps" }));
    await waitFor(() => expect(handlers.onSettings).toHaveBeenLastCalledWith(expect.objectContaining({ membersCanAddRemoveApps: false })));
    expect(screen.getAllByRole("button", { name: "teams.makeOwner" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "teams.makeOwner" }));
    await waitFor(() => expect(handlers.onRole).toHaveBeenCalledWith("u2", TeamRole.Owner));
    fireEvent.click(screen.getByRole("button", { name: "teams.removeMember" }));
    await waitFor(() => expect(handlers.onRemove).toHaveBeenCalledWith("u2"));
    fireEvent.click(screen.getByRole("button", { name: "teams.restoreChannel" }));
    await waitFor(() => expect(handlers.onRestore).toHaveBeenCalledWith("d1"));

    rerender(<TeamManagePanel team={{ ...team, myRole: TeamRole.Member, settings: { ...team.settings, membersCanDeleteRestoreChannels: false } }}
      members={members} currentUserId="u2" deleted={deleted} search={search} {...handlers} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "teams.makeOwner" })).toBeNull();
    expect(screen.queryByRole("button", { name: "teams.restoreChannel" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "teams.leave" }));
    await waitFor(() => expect(handlers.onLeave).toHaveBeenCalled());
  });

  it("lets owners archive, restore and delete; an archived team hides its editing", async () => {
    const onArchive = vi.fn().mockResolvedValue(undefined);
    const onDelete = vi.fn().mockResolvedValue(undefined);
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const props = { members, currentUserId: "me", deleted: [], search: vi.fn().mockResolvedValue([]), onRename: vi.fn(), onSettings: vi.fn(), onAdd: vi.fn(),
      onRole: vi.fn(), onRemove: vi.fn(), onRestore: vi.fn(), onLeave: vi.fn(), onClose: vi.fn(), onArchive, onDelete };
    const { rerender } = render(<TeamManagePanel team={team} {...props} />);
    fireEvent.click(screen.getByRole("button", { name: "teams.archive" }));
    await waitFor(() => expect(onArchive).toHaveBeenCalledWith(true));
    rerender(<TeamManagePanel team={{ ...team, archived: true }} {...props} />);
    expect(screen.getByRole("status").textContent).toBe("teams.archivedNotice");
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.getAllByRole("button", { name: "teams.makeOwner" })).toHaveLength(1);
    fireEvent.click(screen.getByRole("button", { name: "teams.unarchive" }));
    await waitFor(() => expect(onArchive).toHaveBeenCalledWith(false));
    fireEvent.click(screen.getByRole("button", { name: "teams.deleteTeam" }));
    await waitFor(() => expect(onDelete).toHaveBeenCalled());
    expect(confirm).toHaveBeenCalled();
    confirm.mockRestore();
  });

  it("opens a link to a team: a public one is joined, a private one asks its owners (T-056)", async () => {
    const link = { id: "t9", name: "Board", description: "Decisions", visibility: TeamVisibility.Private, member: false, requested: false };
    const onJoin = vi.fn().mockResolvedValue(false);
    render(<TeamLinkPanel link={link} failed={false} onJoin={onJoin} onClose={vi.fn()} />);
    expect(screen.getByText("teams.linkPrivate")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "teams.linkRequest" }));
    expect((await screen.findByRole("status")).textContent).toBe("teams.codeRequested");
    expect(screen.queryByRole("button", { name: "teams.linkRequest" })).toBeNull();
    cleanup();

    render(<TeamLinkPanel link={{ ...link, visibility: TeamVisibility.Public }} failed={false} onJoin={vi.fn().mockResolvedValue(true)} onClose={vi.fn()} />);
    expect(screen.getByRole("button", { name: "teams.linkJoin" })).toBeTruthy();
    cleanup();

    render(<TeamLinkPanel link={{ ...link, requested: true }} failed={false} onJoin={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByRole("status").textContent).toBe("teams.codeRequested");
    cleanup();

    render(<TeamLinkPanel link={null} failed onJoin={vi.fn()} onClose={vi.fn()} />);
    expect(screen.getByRole("status").textContent).toBe("teams.linkGone");
  });
});
