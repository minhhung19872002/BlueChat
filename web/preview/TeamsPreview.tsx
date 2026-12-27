import { PlusOutlined, UsergroupAddOutlined } from "@ant-design/icons";
import { useState } from "react";
import { TeamRole, TeamVisibility, type ChatMessage, type DeletedChannel, type Team, type TeamMember } from "../src/api/types";
import { ChannelCard } from "../src/modules/teams/ChannelCard";
import { ChannelCardContext } from "../src/modules/teams/ChannelMention";
import { ChannelPosts, type ChannelPostView } from "../src/modules/teams/ChannelPosts";
import { ChannelPanel, CreateTeamPanel, JoinTeamPanel, TeamManagePanel } from "../src/modules/teams/TeamPanels";
import { TeamsWorkspace, type ChannelSelection } from "../src/modules/teams/TeamsWorkspace";
import { ChannelSearchPanel } from "../src/modules/teams/ChannelSearchPanel";

const settings = { membersCanCreateUpdateChannels: true, membersCanDeleteRestoreChannels: true, membersCanCreatePrivateChannels: true, membersCanManageTags: true, membersCanMentionTeam: true, membersCanMentionChannel: true, membersCanManageTabs: true };
const initialTeams: Team[] = [
  { id: "project", name: "Dự án mẫu", description: "Nhóm dự án dùng để xem thử", visibility: TeamVisibility.Private, myRole: TeamRole.Owner, settings, archived: false,
    channels: [{ id: "general", name: "Chung", description: null, isGeneral: true, sortOrder: 0, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }, { id: "ideas", name: "Ý tưởng", description: "Gom ý tưởng mới", isGeneral: false, sortOrder: 1, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0, meetingLive: true }] },
  { id: "community", name: "Cộng đồng mẫu", description: null, visibility: TeamVisibility.Public, myRole: TeamRole.Member, archived: false,
    settings: { membersCanCreateUpdateChannels: false, membersCanDeleteRestoreChannels: false, membersCanCreatePrivateChannels: false, membersCanManageTags: false, membersCanMentionTeam: false, membersCanMentionChannel: false, membersCanManageTabs: true },
    channels: [{ id: "news", name: "Thông báo", description: null, isGeneral: true, sortOrder: 0, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }] },
];
const people = [{ userId: "minh", displayName: "Minh", email: "minh@example.test", isGuest: false }, { userId: "lan", displayName: "Lan", email: "lan@example.test", isGuest: false }];
const publicTeams = [{ id: "readers", name: "Câu lạc bộ đọc sách", description: "Mỗi tháng một cuốn", memberCount: 12 }];

const sample = (id: string, senderId: string, bodyText: string): ChatMessage => ({
  id, conversationId: id, sequence: 1, changeSequence: 1, senderId, clientMessageId: id, kind: 0, bodyHtml: "", bodyText, importance: 0, event: null,
  reactions: [], sentAt: new Date().toISOString(), editedAt: null, isDeleted: false, replyTo: null, forwarded: null, mentions: [], attachments: [],
});
const names: Record<string, string> = { me: "Bạn", minh: "Minh", lan: "Lan" };

type Panel = { kind: "create" } | { kind: "join" } | { kind: "manage" | "addChannel"; teamId: string } | { kind: "editChannel" | "find"; teamId: string; channelId: string };

// A local, labelled prototype: every action changes sample data in memory; nothing is sent to a server.
export function TeamsPreview() {
  const [teams, setTeams] = useState(initialTeams);
  const [selected, setSelected] = useState<ChannelSelection | null>(null);
  const [panel, setPanel] = useState<Panel | null>(null);
  const [members, setMembers] = useState<TeamMember[]>([{ userId: "me", displayName: "Bạn", email: null, role: TeamRole.Owner }]);
  const [deleted, setDeleted] = useState<DeletedChannel[]>([]);
  const [posts, setPosts] = useState<Record<string, ChannelPostView[]>>({
    general: [{ postId: "welcome", subject: "Chào mừng", post: sample("welcome", "minh", "Đây là kênh chung của dự án mẫu."), replyCount: 2, replies: [sample("hi", "lan", "Chào cả nhóm!"), { ...sample("all", "lan", "@Chung mai họp nhé, @Dự án mẫu"),
      bodyHtml: '<p><span data-type="mention" data-id="channel">@Chung</span> mai họp nhé, <span data-type="mention" data-id="team">@Dự án mẫu</span></p>' }] }],
  });
  const [newestFirst, setNewestFirst] = useState(true);
  const update = (teamId: string, change: (team: Team) => Team) => setTeams((current) => current.map((team) => team.id === teamId ? change(team) : team));
  const find = (teamId: string) => teams.find((team) => team.id === teamId);

  let view = null;
  if (panel?.kind === "create") {
    view = <CreateTeamPanel search={async (q) => people.filter((person) => person.displayName.toLowerCase().includes(q.toLowerCase()))} onClose={() => setPanel(null)}
      onCreate={async (body) => {
        const id = crypto.randomUUID();
        setTeams((current) => [...current, { id, name: body.name, description: body.description, visibility: body.visibility, myRole: TeamRole.Owner, settings, archived: false,
          channels: [{ id: `${id}-general`, name: body.firstChannelName, description: null, isGeneral: true, sortOrder: 0, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }] }]);
        setPanel(null);
        setSelected({ teamId: id, channelId: `${id}-general` });
      }} />;
  } else if (panel?.kind === "join") {
    view = <JoinTeamPanel search={async () => publicTeams.filter((team) => !teams.some((mine) => mine.id === team.id))} onClose={() => setPanel(null)}
      onJoin={async (teamId) => {
        const team = publicTeams.find((item) => item.id === teamId)!;
        setTeams((current) => [...current, { id: team.id, name: team.name, description: team.description, visibility: TeamVisibility.Public, myRole: TeamRole.Member, settings, archived: false,
          channels: [{ id: `${team.id}-general`, name: "Chung", description: null, isGeneral: true, sortOrder: 0, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }] }]);
        setPanel(null);
      }} />;
  } else if (panel?.kind === "addChannel") {
    const { teamId } = panel;
    view = <ChannelPanel title="Kênh mới" onClose={() => setPanel(null)} allowPrivate teamMembers={members.filter((member) => member.userId !== "me")}
      onSave={async (name, description, type) => {
      const id = crypto.randomUUID();
      update(teamId, (team) => ({ ...team, channels: [...team.channels, { id, name, description, isGeneral: false, sortOrder: team.channels.length, hidden: false, pinnedOrder: null,
        type, myChannelRole: type === 1 ? 0 : null, layout: 0 }] }));
      setPanel(null);
      setSelected({ teamId, channelId: id });
    }} />;
  } else if (panel?.kind === "editChannel") {
    const { teamId, channelId } = panel;
    const channel = find(teamId)?.channels.find((item) => item.id === channelId);
    if (channel) view = <ChannelPanel title={`Sửa kênh ${channel.name}`} initial={channel} onClose={() => setPanel(null)} onSave={async (name, description, _type, _members, layout) => {
      update(teamId, (team) => ({ ...team, channels: team.channels.map((item) => item.id === channelId ? { ...item, name, description, layout: layout ?? item.layout } : item) }));
      setPanel(null);
    }} />;
  } else if (panel?.kind === "find") {
    const { teamId, channelId } = panel;
    const channel = find(teamId)?.channels.find((item) => item.id === channelId);
    // The sample search looks through the channel's sample posts and replies.
    if (channel) view = <ChannelSearchPanel teamId={teamId} channelId={channelId} channelName={channel.name} onClose={() => setPanel(null)}
      onOpenPost={() => setPanel(null)} search={async (q) => ({ people: [], teams: [], files: [], messages: (posts[channelId] ?? []).flatMap((post) =>
        [post.post, ...post.replies].filter((message) => message.bodyText.toLowerCase().includes(q.toLowerCase())).map((message) => ({
          messageId: message.id, conversationId: post.postId, sequence: message.sequence, teamId, channelId, postId: post.postId, senderId: message.senderId,
          senderName: names[message.senderId] ?? null, text: message.bodyText, sentAt: message.sentAt, place: null }))) })} />;
  } else if (panel?.kind === "manage") {
    const team = find(panel.teamId);
    if (team) view = <TeamManagePanel key={team.id} team={team} members={members} deleted={deleted.filter((item) => item.id.startsWith(team.id))} currentUserId="me"
      search={async (q) => people.filter((person) => person.displayName.toLowerCase().includes(q.toLowerCase()))} onClose={() => setPanel(null)}
      onRename={async (name, description) => update(team.id, (item) => ({ ...item, name, description }))}
      onSettings={async (next) => update(team.id, (item) => ({ ...item, settings: next }))}
      onAdd={async (ids) => setMembers((current) => [...current, ...people.filter((person) => ids.includes(person.userId)).map((person) => ({ ...person, role: TeamRole.Member }))])}
      onRole={async (userId, role) => setMembers((current) => current.map((member) => member.userId === userId ? { ...member, role } : member))}
      onRemove={async (userId) => setMembers((current) => current.filter((member) => member.userId !== userId))}
      onRestore={async (id) => {
        const item = deleted.find((entry) => entry.id === id)!;
        setDeleted((current) => current.filter((entry) => entry.id !== id));
        update(team.id, (current) => ({ ...current, channels: [...current.channels, { id: id.slice(team.id.length + 1), name: item.name, description: null, isGeneral: false, sortOrder: current.channels.length, hidden: false, pinnedOrder: null, type: 0, myChannelRole: null, layout: 0 }] }));
      }}
      onLeave={async () => { setTeams((current) => current.filter((item) => item.id !== team.id)); setPanel(null); }}
      onArchive={async (archived) => update(team.id, (item) => ({ ...item, archived }))}
      onDelete={async () => { setTeams((current) => current.filter((item) => item.id !== team.id)); setPanel(null); setSelected(null); }} />;
  }

  // Changes one message (the post or a reply) of a sample post.
  const change = (postId: string, messageId: string, update: (message: ChatMessage) => ChatMessage) => {
    if (!selected) return;
    setPosts((current) => ({ ...current, [selected.channelId]: (current[selected.channelId] ?? []).map((post) => post.postId !== postId ? post : {
      ...post, post: post.post.id === messageId ? update(post.post) : post.post, replies: post.replies.map((reply) => reply.id === messageId ? update(reply) : reply) }) }));
  };
  const channelPosts = selected ? posts[selected.channelId] ?? [] : [];
  const content = selected ? <ChannelPosts layout={find(selected.teamId)?.channels.find((channel) => channel.id === selected.channelId)?.layout === 1 ? "threads" : "posts"} posts={channelPosts} loading={false} nameOf={(id) => names[id] ?? id} formatTime={() => "Vừa xong"} canPost={!find(selected.teamId)?.archived}
    newestFirst={newestFirst} onOrderChange={setNewestFirst} onShowAllReplies={() => undefined}
    onUpload={async (file) => `preview-${file.name}`}
    otherChannels={teams.flatMap((team) => team.channels.filter((channel) => channel.id !== selected.channelId).map((channel) => ({ id: channel.id, label: `${channel.name} · ${team.name}` })))}
    onPost={async (subject, text, announcementColor, alsoIn, _attachmentIds) => {
      const id = crypto.randomUUID();
      // A cross-post lands in each chosen channel as its own post.
      setPosts((current) => {
        const next = { ...current };
        for (const channelId of [selected.channelId, ...alsoIn]) {
          const postId = channelId === selected.channelId ? id : crypto.randomUUID();
          next[channelId] = [{ postId, subject, post: sample(postId, "me", text), replyCount: 0, replies: [], announcementColor }, ...(current[channelId] ?? [])];
        }
        return next;
      });
    }}
    currentUserId="me"
    onEdit={async (postId, messageId, text) => change(postId, messageId, (message) => ({ ...message, bodyText: text, editedAt: new Date().toISOString() }))}
    onDelete={async (postId, messageId, deleted) => change(postId, messageId, (message) => ({ ...message, isDeleted: deleted }))}
    onReact={async (postId, messageId, emoji, present) => change(postId, messageId, (message) => ({ ...message,
      reactions: present ? [...message.reactions.filter((item) => item.emoji !== emoji), { emoji, userIds: ["me"] }] : message.reactions.filter((item) => item.emoji !== emoji) }))}
    onReply={async (postId, text) => setPosts((current) => ({ ...current, [selected.channelId]: (current[selected.channelId] ?? []).map((post) => post.postId === postId
      ? { ...post, replyCount: post.replyCount + 1, replies: [...post.replies, sample(crypto.randomUUID(), "me", text)] } : post) }))} /> : undefined;

  const [team, channel] = [selected && find(selected.teamId), selected && find(selected.teamId)?.channels.find((item) => item.id === selected.channelId)];
  const card = team && channel ? <ChannelCard teamId={team.id} channelId={channel.id} channelName={channel.name} teamName={team.name} kind="standard"
    onNotifications={() => undefined} onCopyLink={() => undefined} onDetails={() => undefined} /> : null;
  return <TeamsWorkspace selected={selected} panel={view} channelCard={card} channelContent={<ChannelCardContext.Provider value={card}>{content}</ChannelCardContext.Provider>}
    teams={teams.map((team) => ({
      id: team.id, name: team.name, channels: team.channels, archived: team.archived,
      canEditChannels: !team.archived && (team.myRole === TeamRole.Owner || team.settings.membersCanCreateUpdateChannels),
      canDeleteChannels: !team.archived && (team.myRole === TeamRole.Owner || team.settings.membersCanDeleteRestoreChannels),
      canCreatePrivate: !team.archived && (team.myRole === TeamRole.Owner || team.settings.membersCanCreatePrivateChannels), isOwner: team.myRole === TeamRole.Owner,
    })).map((team) => ({ ...team, channels: team.channels.map((channel) => ({ ...channel, isPrivate: channel.type === 1, channelOwner: channel.myChannelRole === 0 })) }))}
    onSelect={(selection) => { setPanel(null); setSelected(selection); }}
    onTeamAction={(teamId, action) => {
      if (action === "moveUp" || action === "moveDown") {
        setTeams((current) => {
          const at = current.findIndex((team) => team.id === teamId);
          const to = at + (action === "moveUp" ? -1 : 1);
          if (at < 0 || to < 0 || to >= current.length) return current;
          const next = [...current];
          [next[at], next[to]] = [next[to]!, next[at]!];
          return next;
        });
        return;
      }
      if (action !== "allChannels") setPanel({ kind: action, teamId });
    }}
    onChannelAction={(selection, action) => {
      if (action === "edit") { setPanel({ kind: "editChannel", ...selection }); return; }
      if (action === "find") { setPanel({ kind: "find", ...selection }); return; }
      // The sample data keeps no notification settings.
      if (action === "notifications") return;
      // The sample data has no channel people or moderation to manage.
      if (action === "members" || action === "moderation") return;
      if (action !== "delete") {
        const pinnedCount = teams.flatMap((team) => team.channels).filter((channel) => channel.pinnedOrder != null).length;
        update(selection.teamId, (team) => ({ ...team, channels: team.channels.map((channel) => channel.id !== selection.channelId ? channel
          : action === "pin" ? { ...channel, pinnedOrder: pinnedCount } : action === "unpin" ? { ...channel, pinnedOrder: null } : { ...channel, hidden: action === "hide" }) }));
        return;
      }
      const channel = find(selection.teamId)?.channels.find((item) => item.id === selection.channelId);
      if (!channel) return;
      update(selection.teamId, (team) => ({ ...team, channels: team.channels.filter((item) => item.id !== channel.id) }));
      const now = new Date();
      setDeleted((current) => [...current, { id: `${selection.teamId}-${channel.id}`, name: channel.name, deletedAt: now.toISOString(), restoreUntil: new Date(now.getTime() + 30 * 86_400_000).toISOString() }]);
      setSelected(null);
    }}
    actions={<>
      <button type="button" onClick={() => setPanel({ kind: "create" })}><PlusOutlined aria-hidden="true" />Tạo nhóm</button>
      <button type="button" onClick={() => setPanel({ kind: "join" })}><UsergroupAddOutlined aria-hidden="true" />Tham gia nhóm</button>
    </>} />;
}
