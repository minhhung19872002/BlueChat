import { ApiError } from "../../api/errors";
import { dateFormat, readerTimeZone } from "../../format";
import { withMessageId } from "../../api/messageId";
import { BarChartOutlined, PlusOutlined, TeamOutlined, UsergroupAddOutlined, CheckOutlined } from "@ant-design/icons";
import { App as AntApp } from "antd";
import { OutgoingWebhooksSection } from "./OutgoingWebhooksSection";
import { TeamBotsSection } from "./TeamBotsSection";
import { ExternalChannelsPanel } from "./ExternalChannelsPanel";
import { ExternalTeamInvites, ExternalTeamSharesSection } from "./ExternalTeamShares";
import { externalChannelsApi } from "../../api/externalChannels";
import { useAppAllowed } from "../apps/appAccess";
import { appsApi } from "../../api/apps";
import { WebhooksDialog } from "../chat/WebhooksDialog";
import { WorkflowPlaceContext } from "../chat/RunWorkflow";
import { WorkflowsDialog } from "../chat/WorkflowsDialog";
import { OPEN_WORKFLOWS } from "../chat/composerCommands";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { channelLeftOn, keepChannelTab } from "./channelLeftAs";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { teamLabelsApi } from "../../api/teamLabels";
import { withDlpReason } from "../../api/dlp";
import { channelTargets, forwardMessages } from "../chat/forwarding";
import { ChannelRole, ChannelType, ConversationType, TeamRole, type ChannelShare, type ChannelPost, type Team, type UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { ChannelPosts, revealPostMessage } from "./ChannelPosts";
import { channelPostsKey, useChannelPosts } from "./useChannelPosts";
import { isBlank, type PostDraft } from "./useKeptDraft";
import { CHANNEL_DRAFTS_KEY, channelDraftsApi, type ChannelDraft } from "../../api/channelDrafts";
import { SCHEDULED_POSTS_KEY, scheduledPostsApi } from "../../api/scheduledPosts";
import { ScheduledPosts } from "./ScheduledPosts";
import { PollDialog } from "../chat/PollDialog";
import { PraiseDialog } from "../chat/PraiseDialog";
import { praiseApi } from "../../api/praise";
import { pollsApi } from "../../api/polls";
import { useLinkParams } from "../deepLink";
import { FirstUse } from "../../layout/FirstUse";
import { isPopOutWindow, popOutChannelPost, usePopOutTitle } from "../../layout/popOut";
import { ChannelView } from "./ChannelView";
import { useCalls } from "../../media/CallProvider";
import { ChannelCalendar } from "./ChannelCalendar";
import { PersonCardProvider } from "../../presence/PersonCard";
import { usePersonActions } from "../../presence/usePersonActions";
import { LinksPanel } from "../chat/LinksPanel";
import { ChannelNotePanel } from "./ChannelNotePanel";
import { ChannelSearchPanel } from "./ChannelSearchPanel";
import { ChannelDetailsPanel } from "./ChannelDetailsPanel";
import { ChannelCard } from "./ChannelCard";
import { ChannelCardContext } from "./ChannelMention";
import { AllChannelsPanel } from "./AllChannelsPanel";
import { searchApi } from "../../api/search";
import { FilesPanel } from "../chat/FilesPanel";
import { ChatRecordings } from "../chat/ChatRecordings";
import { ChannelAutoAddSection } from "./ChannelAutoAddSection";
import { ChannelFolders, MoveToFolder } from "./ChannelFolders";
import { ChannelUpload } from "./ChannelUpload";
import { FileTransferBar, useFilePick } from "./FileTransfer";
import { FileVersions } from "../files/FileVersions";
import { uploadFile } from "../../api/tus";
import { ChannelMembersPanel, ChannelNotificationsPanel, ChannelPanel, CreateTeamPanel, JoinTeamPanel, ModerationPanel, TagsSection, TeamLinkPanel, TeamManagePanel } from "./TeamPanels";
import { TeamAnalyticsPanel } from "./TeamAnalyticsPanel";
import { ChannelEmailPanel } from "./ChannelEmailPanel";
import { TeamsWorkspace, type ChannelAction, type ChannelSelection, type TeamAction, type TeamSummary } from "./TeamsWorkspace";
import { FollowedThreads } from "./FollowedThreads";
import { TEAMS_BADGE_REFRESH, markAllChannelActivityRead, markChannelActivityRead } from "../../api/activityBadge";
import type { TrustKind } from "../chat/TrustBadge";


const teamsKey = ["teams"] as const;

type Panel =
  | { kind: "create" }
  | { kind: "join" }
  | { kind: "link"; teamId: string }
  | { kind: "manage"; teamId: string }
  /** Team analytics (T-593): one team, or null for all my teams. */
  | { kind: "analytics"; teamId: string | null }
  | { kind: "addChannel"; teamId: string }
  | { kind: "editChannel"; teamId: string; channelId: string }
  | { kind: "channelMembers"; teamId: string; channelId: string }
  | { kind: "moderation"; teamId: string; channelId: string }
  | { kind: "notifications"; teamId: string; channelId: string }
  | { kind: "find"; teamId: string; channelId: string }
  | { kind: "details"; teamId: string; channelId: string }
  | { kind: "email"; teamId: string; channelId: string }
  | { kind: "allChannels"; teamId: string };

/**
 * What the user may do with a team's channels: owners always; members when the owners allow it; guests when the owners allow
 * guests to (T-060, BUG-147), never private channels. Private channels also need the teams policy to allow them (BUG-146).
 */
function channelRights(team: Team, privateAllowed = true) {
  const owner = team.myRole === TeamRole.Owner && !team.archived;
  const member = team.myRole === TeamRole.Member && !team.archived;
  const guest = team.myRole === TeamRole.Guest && !team.archived;
  return {
    canEditChannels: owner || (member && team.settings.membersCanCreateUpdateChannels) || (guest && (team.settings.guestsCanCreateUpdateChannels ?? false)),
    canDeleteChannels: owner || (member && team.settings.membersCanDeleteRestoreChannels) || (guest && (team.settings.guestsCanDeleteChannels ?? false)),
    canCreatePrivate: privateAllowed && (owner || (member && team.settings.membersCanCreatePrivateChannels)),
    isOwner: team.myRole === TeamRole.Owner,
  };
}

/** Teams and channels of the signed-in user, with creating, joining and managing teams and channels. */
/** The Teams app, or one channel on its own (`embedded`: opened from the combined chat list, T-015). */
export default function TeamsPage({ embedded }: { embedded?: ChannelSelection } = {}) {
  const { message } = AntApp.useApp();
  const calls = useCalls();
  // Profile cards from people's names in posts (T-344).
  const personActions = usePersonActions();
  const { t, i18n } = useTranslation();
  // A DLP policy that allows overriding asks why a post goes out anyway (T-254).
  const askDlp = (title: string) => window.prompt(title || t("chat.dlpReason"));
  // The chats a post can be forwarded to (T-980), read once someone starts to forward; not one I left, blocked or have not accepted.
  const [forwardStarted, setForwardStarted] = useState(false);
  const chatAllowed = useSession((state) => state.me?.chat) !== false;
  const chats = useQuery({ queryKey: ["chats"], queryFn: api.conversations, enabled: forwardStarted });
  const queryClient = useQueryClient();
  const currentUserId = useSession((state) => state.me?.userId) ?? null;
  // Guests neither create teams nor discover public ones (docs/00 D65).
  const isGuest = useSession((state) => state.me?.isGuest) ?? false;
  const canEditSent = useSession((state) => state.me?.editSentMessages) !== false;
  const canDeleteSent = useSession((state) => state.me?.deleteSentMessages) !== false;
  const ownerDeletes = useSession((state) => state.me?.ownerDeleteMessages) !== false;
  const botDeletes = useSession((state) => state.me?.deleteBotMessages) === true;
  // The teams policy (BUG-146): what it turns off is not offered; the server refuses it anyway.
  const createAllowed = useSession((state) => state.me?.createTeams) !== false;
  const privateAllowed = useSession((state) => state.me?.privateChannels) !== false;
  const sharedAllowed = useSession((state) => state.me?.sharedChannels) !== false;
  // The meeting policy's "Meet now" (BUG-134).
  const canMeetNow = useSession((state) => state.me?.meetNow) !== false;
  const canOrgWide = useSession((state) => state.me?.permissions?.includes("chat.admin.teams.edit")) ?? false;
  const me = useSession((state) => state.me);
  // The organisation's apps people may add as channel tabs (D87).
  const apps = useQuery({ queryKey: ["apps", "available"], queryFn: appsApi.available, enabled: !isGuest });
  const [selected, setSelected] = useState<ChannelSelection | null>(embedded ?? null);
  useEffect(() => { if (embedded) setSelected(embedded); }, [embedded?.teamId, embedded?.channelId]); // eslint-disable-line react-hooks/exhaustive-deps
  const [webhooks, setWebhooks] = useState<{ teamId: string; channelId: string } | null>(null);
  const [workflows, setWorkflows] = useState<{ teamId: string; channelId: string; fromMessage?: boolean } | null>(null);
  const pollsAllowed = useAppAllowed("polls");
  const incomingAllowed = useAppAllowed("incomingWebhook");
  const workflowsAllowed = useAppAllowed("workflows") && me?.isGuest !== true;
  const outgoingAllowed = useAppAllowed("outgoingWebhook");
  const websiteAllowed = useAppAllowed("website");
  // A link (from the activity feed): ?team=<id>&channel=<id>&post=<id>, or a team alone (its first channel).
  const linkParams = useLinkParams();
  const [link, setLink] = useState(() => {
    const params = linkParams;
    return params?.get("team") ? { team: params.get("team")!, channel: params.get("channel"), post: params.get("post"), reply: params.get("reply") } : null;
  });
  // A link to a channel's tab (T-591): ?team=…&channel=…&tab=files (read once, for that channel only).
  const linkedTab = useRef(linkParams?.get("tab") ? { channel: linkParams.get("channel"), tab: linkParams.get("tab")! } : null);
  const [openPost, setOpenPost] = useState<string | null>(null);
  const [postsAsked, setPostsAsked] = useState(0);
  // This window shows one channel conversation (T-752): only that post, with all its replies and the reply box.
  const [windowPost] = useState(() => (isPopOutWindow() ? linkParams?.get("post") ?? null : null));
  // A linked reply (T-440): shown and focused once its post is open with all its replies.
  const linkedReply = useRef<string | null>(null);
  // The open channel stays in the address, so reloading or copying it keeps the channel (the link above is read once).
  useEffect(() => {
    if (embedded || link || !selected || isPopOutWindow() || window.location.pathname !== "/teams") return; // a window of its own keeps its post (BUG-169)
    const search = `?team=${encodeURIComponent(selected.teamId)}&channel=${encodeURIComponent(selected.channelId)}`;
    if (window.location.search !== search) window.history.replaceState(window.history.state, "", `/teams${search}${window.location.hash}`);
  }, [embedded, link, selected?.teamId, selected?.channelId]); // eslint-disable-line react-hooks/exhaustive-deps
  const [pollOpen, setPollOpen] = useState(false);
  const [praiseOpen, setPraiseOpen] = useState(false);
  const [panel, setPanel] = useState<Panel | null>(null);
  // Shared channels of other organisations the person is in (T-073, D92).
  const externalChannels = useQuery({ queryKey: ["external-channels"], queryFn: externalChannelsApi.list, enabled: !embedded && !isGuest });
  // Invites of other organisations' shared channels for teams I own (T-073).
  const externalInvites = useQuery({ queryKey: ["external-channel-invites"], queryFn: externalChannelsApi.invites, enabled: !embedded && !isGuest });
  const externalCount = (externalChannels.data?.length ?? 0) + (externalInvites.data?.length ?? 0);
  // ?external=1 (a notification of another organisation's shared channel) opens their list.
  const [showExternal, setShowExternal] = useState(() => linkParams?.get("external") === "1");
  const teams = useQuery({ queryKey: teamsKey, queryFn: api.teams });
  const linkTeamId = panel?.kind === "link" ? panel.teamId : null;
  const teamLink = useQuery({ queryKey: ["teams", linkTeamId ?? "none", "link"], queryFn: () => api.teamLink(linkTeamId!), enabled: linkTeamId !== null, retry: false });
  const manageId = panel?.kind === "manage" ? panel.teamId : null;
  const members = useQuery({ queryKey: ["teams", manageId ?? "none", "members"], queryFn: () => api.teamMembers(manageId!), enabled: manageId !== null });
  // Whose posts a search in the channel can be narrowed to (T-364).
  const findTeamId = panel?.kind === "find" ? panel.teamId : null;
  const findPeople = useQuery({ queryKey: ["teams", findTeamId ?? "none", "members"], queryFn: () => api.teamMembers(findTeamId!), enabled: findTeamId !== null });
  const deleted = useQuery({ queryKey: ["teams", manageId ?? "none", "deleted"], queryFn: () => api.deletedChannels(manageId!), enabled: manageId !== null });
  const requests = useQuery({ queryKey: ["teams", manageId ?? "none", "requests"], queryFn: () => api.teamRequests(manageId!), enabled: manageId !== null });
  const manageOwner = manageId !== null && (teams.data ?? []).some((team) => team.id === manageId && team.myRole === TeamRole.Owner);
  const teamTags = useQuery({ queryKey: ["teams", manageId ?? "none", "tags"], queryFn: () => api.teamTags(manageId!), enabled: manageId !== null });
  const privateChannels = useQuery({ queryKey: ["teams", manageId ?? "none", "private"], queryFn: () => api.privateChannels(manageId!), enabled: manageOwner });
  const labels = useQuery({ queryKey: ["team-labels"], queryFn: teamLabelsApi.list, enabled: panel?.kind === "create" || panel?.kind === "manage" });
  const templates = useQuery({ queryKey: ["teams", "templates", i18n.language], queryFn: api.teamTemplates, enabled: panel?.kind === "create" });
  const channelInvites = useQuery({ queryKey: ["teams", manageId ?? "none", "channel-invites"], queryFn: () => api.channelInvites(manageId!), enabled: manageOwner });
  const peopleTeamId = panel && "teamId" in panel ? panel.teamId : null;
  const panelPeople = useQuery({ queryKey: ["teams", peopleTeamId ?? "none", "members"], queryFn: () => api.teamMembers(peopleTeamId!), enabled: peopleTeamId !== null && panel?.kind !== "manage" });
  const channelMembersId = panel?.kind === "channelMembers" ? panel : null;
  const channelShares = useQuery<ChannelShare[]>({ queryKey: ["teams", channelMembersId?.teamId ?? "none", "channel", channelMembersId?.channelId ?? "none", "shares"],
    queryFn: () => api.channelShares(channelMembersId!.teamId, channelMembersId!.channelId),
    enabled: channelMembersId !== null && (teams.data ?? []).some((team) => team.channels.some((channel) => channel.id === channelMembersId.channelId && channel.type === ChannelType.Shared)) });
  const channelPeople = useQuery({ queryKey: ["teams", channelMembersId?.teamId ?? "none", "channel", channelMembersId?.channelId ?? "none", "people"],
    queryFn: () => api.channelMembers(channelMembersId!.teamId, channelMembersId!.channelId), enabled: channelMembersId !== null });
  const posts = useChannelPosts(selected?.teamId, selected?.channelId);
  const moderation = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "moderation"],
    queryFn: () => api.channelModeration(selected!.teamId, selected!.channelId), enabled: selected !== null });
  const people = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "members"], queryFn: () => api.teamMembers(selected!.teamId), enabled: selected !== null });
  // Pinned posts (T-736).
  const pins = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "pins"],
    queryFn: () => api.channelPins(selected!.teamId, selected!.channelId), enabled: selected !== null });
  const pinnedIds = useMemo(() => new Set((pins.data?.posts ?? []).map((post) => post.postId)), [pins.data]);
  // What I have written in channels and not sent (T-943).
  const channelDrafts = useQuery({ queryKey: CHANNEL_DRAFTS_KEY, queryFn: channelDraftsApi.list });
  // Posts whose every reply the user asked to see, as last loaded.
  const scheduledPosts = useQuery({ queryKey: SCHEDULED_POSTS_KEY, queryFn: scheduledPostsApi.list });
  const reloadScheduled = () => queryClient.invalidateQueries({ queryKey: SCHEDULED_POSTS_KEY });
  const deleteScheduled = async (id: string) => { await scheduledPostsApi.remove(id); await reloadScheduled(); };
  const [fullPosts, setFullPosts] = useState<Record<string, ChannelPost>>({});
  const [newestFirst, setNewestFirst] = useState(() => localStorage.getItem("bc.posts.newestFirst") !== "false");

  const refresh = useCallback(async () => { await queryClient.invalidateQueries({ queryKey: teamsKey }); }, [queryClient]);
  // "Attach files" from the cloud in channel posts (T-338): the same list as in chats, kept stable for the picker.
  const loadCloudFiles = useCallback(() => api.filesOverview("recent"), []);
  const openChannel = useRef<{ channelId?: string; reload: (postId: string) => Promise<void> }>({ reload: async () => undefined });
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type === "team.changed") void refresh();
    // A channel of another organisation has something new (T-954).
    if (event.type === "channel.external.activity") void queryClient.invalidateQueries({ queryKey: ["external-channels"], exact: true });
    if (event.type === "channel.read") {
      // Read in another window or on another device (T-954): null for every channel.
      const channelId = (event.payload as { channelId?: string | null }).channelId ?? null;
      queryClient.setQueryData<Team[]>(teamsKey, (all) => all?.map((team) => ({ ...team,
        channels: team.channels.map((channel) => channelId === null || channel.id === channelId ? { ...channel, unread: false, mentioned: false } : channel) })));
      window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
    }
    // Mine changed on another device, or the server sent one or could not (T-986).
    if (event.type === "channel.scheduled.changed" || event.type === "chat.scheduled.sent" || event.type === "chat.scheduled.failed")
      void queryClient.invalidateQueries({ queryKey: SCHEDULED_POSTS_KEY });
    if (event.type === "channel.draft.changed") void queryClient.invalidateQueries({ queryKey: CHANNEL_DRAFTS_KEY });
    if (event.type === "channel.activity") {
      const { teamId, channelId, postId } = event.payload as { teamId?: string; channelId?: string; postId?: string };
      // The open channel's posts are not read again from the start for one of them.
      const shown = postId && channelId === openChannel.current.channelId ? JSON.stringify(channelPostsKey(teamId, channelId)) : null;
      void queryClient.invalidateQueries({ queryKey: ["teams", teamId ?? "none", "channel"], predicate: (query) => JSON.stringify(query.queryKey) !== shown });
      if (shown) openChannel.current.reload(postId!).catch(() => undefined);
      // The list's "meeting going on" marks follow a meeting starting or ending in a post (T-326).
      void queryClient.invalidateQueries({ queryKey: teamsKey, exact: true });
    }
  }), [queryClient, refresh]);
  // The post opened from a link, a pin or a search; with a new object each time it is opened.
  const [linked, setLinked] = useState<{ postId: string; reply: string | null } | null>(null);
  useEffect(() => { setFullPosts({}); setLinked(null); }, [selected?.teamId, selected?.channelId]);

  const list = teams.data ?? [];
  /** A channel by the team it lives in, with the team it is listed under (they differ for a channel shared with one of ours). */
  const locate = (teamId: string, channelId: string) => {
    for (const team of list) {
      const channel = team.channels.find((item) => item.id === channelId && (item.hostTeamId ?? team.id) === teamId);
      if (channel) return { team, channel };
    }
    return undefined;
  };
  // A shared channel's own people, some of another organisation (D92): their names and "External" badges in its posts (T-329).
  const selectedShared = selected ? locate(selected.teamId, selected.channelId)?.channel.type === ChannelType.Shared : false;
  const sharedPeople = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "people"],
    queryFn: () => api.channelMembers(selected!.teamId, selected!.channelId), enabled: selectedShared });
  useEffect(() => {
    if (!link || !teams.isSuccess) return;
    setLink(null);
    const channelId = link.channel ?? list.find((team) => team.id === link.team)?.channels[0]?.id;
    if (channelId && locate(link.team, channelId)) {
      setSelected({ teamId: link.team, channelId });
      if (link.post) setOpenPost(link.post);
      linkedReply.current = link.post ? link.reply : null;
    } else if (!list.some((team) => team.id === link.team)) {
      // A link to a team the person is not in (T-056): offer to join it, or to ask its owners.
      setPanel({ kind: "link", teamId: link.team });
    }
  }, [link, teams.isSuccess]);
  const summaries: TeamSummary[] = useMemo(() => list.map((team) => ({
    id: team.id, name: team.name, archived: team.archived, imageKey: team.imageKey, sharedOnly: team.sharedOnly, expiresAt: team.expiresAt, label: team.label, ...channelRights(team, privateAllowed),
    channels: team.channels.map((channel) => ({ id: channel.id, name: channel.name, description: channel.description, isGeneral: channel.isGeneral,
      hidden: channel.hidden, pinnedOrder: channel.pinnedOrder, isPrivate: channel.type !== ChannelType.Standard, isShared: channel.type === ChannelType.Shared, meetingLive: channel.meetingLive, archived: channel.archived, unread: channel.unread, mentioned: channel.mentioned, channelOwner: channel.myChannelRole === ChannelRole.Owner,
      hostTeamId: channel.hostTeamId })),
  })), [list, privateAllowed]);
  // Opening a channel clears its share of the Teams badge (T-092: "The count clears when the channel is opened").
  // The visit before this one (T-471) is kept for the "New messages" line, then this opening becomes the visit.
  const [visit, setVisit] = useState<{ channelId: string; since: string | null } | null>(null);
  // Visits in this window, newer than the list loaded at the start.
  const visitedHere = useRef(new Map<string, string>());
  useEffect(() => {
    if (!selected || !teams.isSuccess || visit?.channelId === selected.channelId) return;
    const fromServer = locate(selected.teamId, selected.channelId)?.channel.lastVisitedAt ?? null;
    const here = visitedHere.current.get(selected.channelId) ?? null;
    setVisit({ channelId: selected.channelId, since: fromServer && here ? (Date.parse(fromServer) > Date.parse(here) ? fromServer : here) : fromServer ?? here });
    visitedHere.current.set(selected.channelId, new Date().toISOString());
    void markChannelActivityRead(selected.channelId).catch(() => undefined);
  }, [selected?.channelId, teams.isSuccess]);
  // What comes while the channel is on the screen is read there (T-954); in a hidden window it waits until the window is seen.
  useEffect(() => {
    if (!selected) return;
    let waiting = false;
    let timer: number | null = null;
    const read = () => {
      if (!waiting || timer !== null || document.visibilityState !== "visible") return;
      timer = window.setTimeout(() => {
        timer = null;
        waiting = false;
        void markChannelActivityRead(selected.channelId).catch(() => undefined);
      }, 1000);
    };
    const off = onEvent((event: UserEvent) => {
      if (event.type !== "channel.activity" || (event.payload as { channelId?: string }).channelId !== selected.channelId) return;
      waiting = true;
      read();
    });
    document.addEventListener("visibilitychange", read);
    return () => { off(); document.removeEventListener("visibilitychange", read); if (timer !== null) { window.clearTimeout(timer); void markChannelActivityRead(selected.channelId).catch(() => undefined); } };
  }, [selected?.channelId]);
  // A channel or team that disappeared (deleted, left, removed) is no longer selected.
  useEffect(() => {
    if (selected && teams.isSuccess && !locate(selected.teamId, selected.channelId)) setSelected(embedded ?? null);
    // (A link panel is about a team the person is not in yet.)
    if (panel && panel.kind !== "link" && "teamId" in panel && !("channelId" in panel ? locate(panel.teamId, panel.channelId) : list.some((team) => team.id === panel.teamId))
      && teams.isSuccess) setPanel(null);
  }, [list, panel, selected, teams.isSuccess]);

  const find = (teamId: string) => list.find((team) => team.id === teamId);
  // Dragged onto another team (T-075): the team takes that team's place; the others keep their order.
  const onMoveTeam = (teamId: string, toTeamId: string) => {
    const ids = list.filter((team) => !team.archived && !team.sharedOnly).map((team) => team.id);
    const from = ids.indexOf(teamId);
    const to = ids.indexOf(toTeamId);
    if (from < 0 || to < 0 || from === to) return;
    ids.splice(from, 1);
    ids.splice(to, 0, teamId);
    void api.reorderTeams([...ids, ...list.filter((team) => team.archived && !team.sharedOnly).map((team) => team.id)]).then(refresh);
  };
  // A pinned channel dragged onto another (T-075): it takes that channel's place in the "Pinned" section.
  const onMovePinned = (channelId: string, toChannelId: string) => {
    const ids = [...new Map(list.flatMap((team) => team.channels).filter((channel) => channel.pinnedOrder != null)
      .map((channel) => [channel.id, channel.pinnedOrder!] as const)).entries()].sort((a, b) => a[1] - b[1]).map(([id]) => id);
    const from = ids.indexOf(channelId);
    const to = ids.indexOf(toChannelId);
    if (from < 0 || to < 0 || from === to) return;
    ids.splice(from, 1);
    ids.splice(to, 0, channelId);
    void api.reorderPinnedChannels(ids).then(refresh);
  };
  const onTeamAction = (teamId: string, action: TeamAction) => {
    if (action === "moveUp" || action === "moveDown") {
      // The user's own order of the active teams; archived ones stay last.
      // Teams seen only through a shared channel are not the user's to order.
      const ids = list.filter((team) => !team.archived && !team.sharedOnly).map((team) => team.id);
      const at = ids.indexOf(teamId);
      const to = at + (action === "moveUp" ? -1 : 1);
      if (at < 0 || to < 0 || to >= ids.length) return;
      [ids[at], ids[to]] = [ids[to]!, ids[at]!];
      void api.reorderTeams([...ids, ...list.filter((team) => team.archived && !team.sharedOnly).map((team) => team.id)]).then(refresh);
      return;
    }
    if (action === "allChannels") { setPanel({ kind: "allChannels", teamId }); return; }
    setPanel(action === "manage" ? { kind: "manage", teamId } : { kind: "addChannel", teamId });
  };
  const onChannelAction = (selection: ChannelSelection, action: ChannelAction) => {
    if (action === "edit") { setPanel({ kind: "editChannel", ...selection }); return; }
    if (action === "members") { setPanel({ kind: "channelMembers", ...selection }); return; }
    if (action === "moderation") { setPanel({ kind: "moderation", ...selection }); return; }
    if (action === "notifications") { setPanel({ kind: "notifications", ...selection }); return; }
    if (action === "find") { setPanel({ kind: "find", ...selection }); return; }
    if (action === "details") { setPanel({ kind: "details", ...selection }); return; }
    if (action === "email") { setPanel({ kind: "email", ...selection }); return; }
    if (action === "archive" || action === "restore") {
      if (action === "archive" && !window.confirm(t("teams.archiveChannelConfirm"))) return;
      void api.setChannelArchived(selection.teamId, selection.channelId, action === "archive").then(() => refresh(), () => message.error(t("teams.archiveChannelFailed")));
      return;
    }
    if (action === "copyLink") {
      // Opens the channel for anyone who may see it (T-590); others get the page's usual "not found".
      const link = `${window.location.origin}/teams?team=${encodeURIComponent(selection.teamId)}&channel=${encodeURIComponent(selection.channelId)}`;
      void navigator.clipboard?.writeText(link).then(() => message.success(t("teams.channelLinkCopied")), () => message.error(t("teams.channelLinkFailed")));
      return;
    }
    if (action !== "delete") {
      const change = action === "pin" || action === "unpin" ? { pinned: action === "pin" } : { hidden: action === "hide" };
      void api.setChannelPreference(selection.teamId, selection.channelId, change).then(refresh);
      return;
    }
    const channel = locate(selection.teamId, selection.channelId)?.channel;
    if (!channel || !window.confirm(t("teams.deleteConfirm", { name: channel.name }))) return;
    void api.deleteChannel(selection.teamId, selection.channelId).then(refresh);
  };
  const reloadManaged = async (teamId: string) => {
    await refresh();
    await queryClient.invalidateQueries({ queryKey: ["teams", teamId] });
  };

  let panelView = null;
  if (panel?.kind === "create") {
    panelView = <CreateTeamPanel search={api.people} onClose={() => setPanel(null)} templates={templates.data ?? []} orgWide={canOrgWide} labels={labels.data ?? []}
      ownedTeams={list.filter((team) => team.myRole === TeamRole.Owner).map((team) => ({ id: team.id, name: team.name, label: team.label }))}
      onCopy={async (sourceId, body) => {
        const team = await api.copyTeam(sourceId, body);
        await refresh();
        setPanel(null);
        const first = team.channels[0];
        if (first) setSelected({ teamId: team.id, channelId: first.id });
      }}
      onCreate={async (body) => {
      const team = await api.createTeam(body);
      await refresh();
      setPanel(null);
      const first = team.channels[0];
      if (first) setSelected({ teamId: team.id, channelId: first.id });
    }} />;
  } else if (panel?.kind === "link") {
    panelView = <TeamLinkPanel link={teamLink.data ?? null} failed={teamLink.isError} onClose={() => setPanel(null)} onJoin={async () => {
      const result = await api.joinTeamWithLink(panel.teamId);
      if (!result.team) return false;
      await refresh();
      setPanel(null);
      const first = result.team.channels[0];
      if (first) setSelected({ teamId: result.team.id, channelId: first.id });
      return true;
    }} />;
  } else if (panel?.kind === "join") {
    const joined = async (team: Team) => {
      await refresh();
      setPanel(null);
      const first = team.channels[0];
      if (first) setSelected({ teamId: team.id, channelId: first.id });
    };
    panelView = <JoinTeamPanel search={api.publicTeams} onClose={() => setPanel(null)} onJoinWithCode={async (code) => {
      const result = await api.joinTeamWithCode(code);
      if (result.team) await joined(result.team);
      else return result.requestedTeamName ?? "";
    }} onRequest={async (teamId) => {
      const result = await api.joinTeamWithLink(teamId);
      if (result.team) await joined(result.team);
      else return result.requestedTeamName ?? "";
    }} onJoin={async (teamId) => {
      const team = await api.joinTeam(teamId);
      await refresh();
      setPanel(null);
      const first = team.channels[0];
      if (first) setSelected({ teamId: team.id, channelId: first.id });
    }} />;
  } else if (panel?.kind === "addChannel") {
    const teamId = panel.teamId;
    const rights = find(teamId) ? channelRights(find(teamId)!, privateAllowed) : null;
    panelView = <ChannelPanel key={`add-${teamId}`} title={t("teams.newChannel")} onClose={() => setPanel(null)}
      allowStandard={rights?.canEditChannels ?? false} allowPrivate={rights?.canCreatePrivate ?? false}
      allowShared={sharedAllowed && find(teamId)?.myRole === TeamRole.Owner && !find(teamId)?.archived} search={api.people}
      teamMembers={(panelPeople.data ?? []).filter((person) => person.userId !== currentUserId)}
      onSave={async (name, description, type, memberIds) => {
      const channel = await api.createChannel(teamId, name, description, type, memberIds);
      await refresh();
      setPanel(null);
      setSelected({ teamId, channelId: channel.id });
    }} />;
  } else if (panel?.kind === "editChannel") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel) {
      panelView = <ChannelPanel key={`edit-${channelId}`} title={t("teams.editChannel", { name: channel.name })} initial={channel} onClose={() => setPanel(null)}
        onSave={async (name, description, _type, _members, layout) => { await api.updateChannel(teamId, channelId, name, description, layout); await refresh(); setPanel(null); }} />;
    }
  } else if (panel?.kind === "email") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel) panelView = <ChannelEmailPanel key={`email-${channelId}`} teamId={teamId} channelId={channelId} channelName={channel.name} onClose={() => setPanel(null)} />;
  } else if (panel?.kind === "notifications") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel) panelView = <ChannelNotificationsPanel key={`notify-${channelId}`} channelName={channel.name} onClose={() => setPanel(null)}
      notifications={channel.notifications ?? { newPosts: false, banner: true, includeThreadReplies: false, muted: false, tagMentions: true }}
      onChange={async (change) => { await api.setChannelNotifications(teamId, channelId, change); await refresh();
        // Followed posts come and go with the setting, and with muting it (T-981).
        if (change.followNewPosts !== undefined || change.muted !== undefined) {
          void queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] });
          window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
        } }} />;
  } else if (panel?.kind === "find") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel) panelView = <ChannelSearchPanel key={`find-${channelId}`} teamId={teamId} channelId={channelId} channelName={channel.name} search={searchApi.search}
      people={findPeople.data ?? []}
      onClose={() => setPanel(null)} onOpenPost={(postId) => { setPanel(null); setSelected({ teamId, channelId }); setOpenPost(postId); }} />;
  } else if (panel?.kind === "allChannels") {
    const team = list.find((item) => item.id === panel.teamId);
    if (team) panelView = <AllChannelsPanel key={`all-${team.id}`} team={team} isOwner={team.myRole === TeamRole.Owner} onClose={() => setPanel(null)}
      onShow={async (channelId, show) => { await api.setChannelPreference(team.id, channelId, { hidden: !show }); await refresh(); }}
      onRecommend={async (channelId, recommended) => { await api.setChannelRecommended(team.id, channelId, recommended); await refresh(); }}
      onOpen={(channelId) => { setPanel(null); setSelected({ teamId: team.id, channelId }); }} />;
  } else if (panel?.kind === "details") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel) panelView = <ChannelDetailsPanel key={`details-${channelId}`} teamId={teamId} channelId={channelId} channelName={channel.name}
      onClose={() => setPanel(null)} onSeeAllPeople={() => setPanel({ kind: "channelMembers", teamId, channelId })}
      onOpenPost={(postId) => { setPanel(null); setSelected({ teamId, channelId }); setOpenPost(postId); }} />;
  } else if (panel?.kind === "moderation") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    if (channel && moderation.data && selected?.channelId === channelId) panelView = <ModerationPanel key={channelId} channelName={channel.name} moderation={moderation.data}
      teamMembers={panelPeople.data ?? []} onClose={() => setPanel(null)}
      onSave={async (value) => {
        await api.setChannelModeration(teamId, channelId, value);
        await queryClient.invalidateQueries({ queryKey: ["teams", teamId, "channel", channelId, "moderation"] });
        setPanel(null);
      }} />;
  } else if (panel?.kind === "channelMembers") {
    const { teamId, channelId } = panel;
    const channel = locate(teamId, channelId)?.channel;
    const reloadPeople = async () => {
      await queryClient.invalidateQueries({ queryKey: ["teams", teamId, "channel", channelId, "people"] });
      await queryClient.invalidateQueries({ queryKey: ["teams", teamId, "channel", channelId, "shares"] });
      await refresh();
    };
    const shared = channel?.type === ChannelType.Shared;
    if (channel) panelView = <ChannelMembersPanel key={channelId} channelName={channel.name} members={channelPeople.data ?? []} teamMembers={panelPeople.data ?? []}
      currentUserId={currentUserId} onClose={() => setPanel(null)}
      search={shared ? api.people : undefined} shares={shared ? channelShares.data ?? [] : undefined}
      ownedTeams={list.filter((team) => team.myRole === TeamRole.Owner && team.id !== teamId && !team.sharedOnly).map((team) => ({ id: team.id, name: team.name }))}
      onShare={async (target) => { await api.shareChannel(teamId, channelId, target); await reloadPeople(); }}
      onUnshare={async (target) => { await api.unshareChannel(teamId, channelId, target); await reloadPeople(); }}
      onApprove={async (target, approve) => { await api.approveChannelShare(teamId, channelId, target, approve); await reloadPeople(); }}
      onFindTeams={async (ownerId) => (await api.channelShareTargets(teamId, channelId, ownerId)).map((team) => ({ id: team.teamId, name: team.teamName }))}
      onAdd={async (userIds) => { await api.addChannelMembers(teamId, channelId, userIds); await reloadPeople(); }}
      onAddExternal={shared && !isGuest ? async (address) => { await externalChannelsApi.addMember(teamId, channelId, address); await reloadPeople(); } : undefined}
      externalTeams={shared && !isGuest ? <ExternalTeamSharesSection teamId={teamId} channelId={channelId} /> : undefined}
      autoAdd={isGuest ? undefined : <ChannelAutoAddSection teamId={teamId} channelId={channelId} tagged={find(teamId)?.tagsEnabled !== false} onSaved={reloadPeople} />}
      onRole={async (userId, role) => { await api.setChannelRole(teamId, channelId, userId, role); await reloadPeople(); }}
      onRemove={async (userId) => {
        await api.removeChannelMember(teamId, channelId, userId);
        if (userId === currentUserId) { setPanel(null); await refresh(); } else await reloadPeople();
      }} />;
  } else if (panel?.kind === "analytics") {
    panelView = <TeamAnalyticsPanel key={panel.teamId ?? "all"} teamId={panel.teamId} onTeam={(teamId) => setPanel({ kind: "analytics", teamId })}
      onClose={() => setPanel(null)} />;
  } else if (panel?.kind === "manage") {
    const team = find(panel.teamId);
    if (team) {
      panelView = <TeamManagePanel key={team.id} team={team} members={members.data ?? []} deleted={deleted.data ?? []} currentUserId={currentUserId} search={api.people}
        onClose={() => setPanel(null)} onAnalytics={() => setPanel({ kind: "analytics", teamId: team.id })}
        labels={labels.data ?? []}
        onRename={async (name, description, visibility, labelId) => { await api.updateTeam(team.id, name, description, visibility, labelId); await refresh(); }}
        onSettings={async (settings) => { await api.updateTeamSettings(team.id, settings); await refresh(); }}
        onAdd={async (userIds) => { await api.addTeamMembers(team.id, userIds, TeamRole.Member); await reloadManaged(team.id); }}
        onInviteGuest={async (email, displayName) => { await api.inviteTeamGuest(team.id, email, displayName); await reloadManaged(team.id); }}
        onRole={async (userId, role) => { await api.setTeamRole(team.id, userId, role); await reloadManaged(team.id); }}
        onRemove={async (userId) => { await api.removeTeamMember(team.id, userId); await reloadManaged(team.id); }}
        onRestore={async (channelId) => { await api.restoreChannel(team.id, channelId); await reloadManaged(team.id); }}
        onUnarchive={async (channelId) => { await api.setChannelArchived(team.id, channelId, false); await refresh(); }}
        onLeave={async () => { await api.leaveTeam(team.id); setPanel(null); await refresh(); }}
        onArchive={async (archived) => { await api.archiveTeam(team.id, archived); await refresh(); }}
        onRenew={async () => { await api.renewTeam(team.id); await refresh(); }}
        onCode={async (generate) => { await api.setTeamCode(team.id, generate); await refresh(); }}
        requests={requests.data ?? []}
        privateChannels={privateChannels.data ?? []}
        channelInvites={channelInvites.data ?? []}
        onAnswerInvite={async (channelId, accept) => {
          await api.answerChannelInvite(team.id, channelId, accept);
          await queryClient.invalidateQueries({ queryKey: ["teams", team.id, "channel-invites"] });
          await refresh();
        }}
        onImage={async (file) => {
          // The image travels through the team's first channel, like any file posted there, and becomes the team image.
          const first = team.channels.find((channel) => channel.isGeneral) ?? team.channels[0]!;
          const fileId = file ? await uploadFile({ teamId: team.id, channelId: first.id }, file) : null;
          await api.setTeamImage(team.id, fileId);
          await refresh();
        }}
        onAvatar={async (avatar) => { await api.setTeamImage(team.id, null, avatar); await refresh(); }}
        appsSection={<>
          <OutgoingWebhooksSection teamId={team.id} canManage={!team.archived && team.myRole === TeamRole.Owner && outgoingAllowed} />
          <TeamBotsSection teamId={team.id} canManage={!team.archived && (team.myRole === TeamRole.Owner
            || (team.myRole === TeamRole.Member && (team.settings.membersCanAddRemoveApps ?? true)))} />
        </>}
        tagsSection={team.tagsEnabled !== false && <TagsSection tags={teamTags.data ?? []} members={members.data ?? []}
          canManage={!team.archived && (team.myRole === TeamRole.Owner || (team.myRole === TeamRole.Member && team.settings.membersCanManageTags)
            || (team.myRole === TeamRole.Guest && team.settings.guestsCanManageTags === true))}
          onCreate={async (name, userIds, description) => { await api.createTeamTag(team.id, name, userIds, description); await reloadManaged(team.id); }}
          onUpdate={async (tagId, name, userIds, description) => { await api.updateTeamTag(team.id, tagId, name, userIds, description); await reloadManaged(team.id); }}
          onDelete={async (tagId) => { await api.deleteTeamTag(team.id, tagId); await reloadManaged(team.id); }} />}
        onDeletePrivate={async (channelId) => { await api.deleteChannel(team.id, channelId); await reloadManaged(team.id); }}
        onRequest={async (userIds) => { await api.requestTeamMembers(team.id, userIds); await reloadManaged(team.id); }}
        onAnswer={async (userId, accept) => { await api.answerTeamRequest(team.id, userId, accept); await reloadManaged(team.id); }}
        onDelete={async () => { await api.deleteTeam(team.id); setPanel(null); await refresh(); }} />;
    }
  }

  const formatTime = (iso: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso));
  const nameOf = (userId: string) => people.data?.find((person) => person.userId === userId)?.displayName
    ?? (selectedShared ? sharedPeople.data?.find((person) => person.userId === userId)?.displayName : undefined) ?? t("posts.someone");
  // Trust badges by names in posts (T-329): team guests by the team's role, people of another organisation in a shared channel.
  const trustOf = (userId: string): TrustKind | undefined => selectedShared && sharedPeople.data?.find((person) => person.userId === userId)?.external ? "external"
    : people.data?.find((person) => person.userId === userId)?.role === TeamRole.Guest ? "guest" : undefined;
  // The team the selected channel is listed under (its own, or one it is shared with).
  const selectedTeam = selected ? locate(selected.teamId, selected.channelId)?.team : undefined;
  usePopOutTitle(selectedTeam && selected && `# ${selectedTeam.channels.find((c) => c.id === selected.channelId)?.name ?? ""} · ${selectedTeam.name}`);
  // Read only: the team or this channel is archived (T-066, T-738).
  const frozen = Boolean(selectedTeam?.archived || (selected ? locate(selected.teamId, selected.channelId)?.channel.archived : false));
  const loadFull = async (postId: string) => {
    const full = await api.channelPost(selected!.teamId, selected!.channelId, postId);
    setFullPosts((current) => ({ ...current, [postId]: full }));
    return full;
  };
  // "/workflows" typed in this channel (T-911).
  useEffect(() => {
    if (!selected || frozen || !workflowsAllowed) return;
    const open = () => setWorkflows({ teamId: selected.teamId, channelId: selected.channelId });
    window.addEventListener(OPEN_WORKFLOWS, open);
    return () => window.removeEventListener(OPEN_WORKFLOWS, open);
  }, [frozen, selected, workflowsAllowed]);
  // A linked post opens with all its replies.
  useEffect(() => {
    if (!openPost || !selected) return;
    setOpenPost(null);
    setPostsAsked((times) => times + 1);
    const reply = linkedReply.current;
    linkedReply.current = null;
    const postId = openPost;
    const { channelId } = selected;
    void loadFull(postId).then((full) => {
      if (openChannel.current.channelId !== channelId) return;
      setLinked({ postId, reply });
      revealPostMessage(reply ?? full.post.id);
    }).catch((failure: unknown) => { void message.error(failure instanceof ApiError ? failure.title : t("people.failed")); });
  }, [openPost, selected]);
  const reloadPost = async (postId: string) => {
    if (fullPosts[postId]) await loadFull(postId);
    await posts.changed(postId);
  };
  openChannel.current = { channelId: selected?.channelId, reload: reloadPost };
  // An opened post older than those loaded stands below them, until they reach it.
  const furtherDown = linked && fullPosts[linked.postId] && !posts.isLoading && !posts.posts.some((post) => post.postId === linked.postId) ? fullPosts[linked.postId]! : null;
  const [showFiles, setShowFiles] = useState(false);
  const [showLinks, setShowLinks] = useState(false);
  const [showNotes, setShowNotes] = useState(false);
  const [folder, setFolder] = useState<string | null>(null);
  useEffect(() => { setShowFiles(false); setShowLinks(false); setShowNotes(false); setFolder(null); }, [selected?.channelId]);
  const noteKey = ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "note"] as const;
  const channelNote = useQuery({ queryKey: noteKey, queryFn: () => api.channelNote(selected!.teamId, selected!.channelId), enabled: selected !== null && showNotes });
  const mentions = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "mentions"],
    queryFn: () => api.channelMentions(selected!.teamId, selected!.channelId), enabled: selected !== null });
  const mentionItems = useMemo(() => [
    ...(mentions.data?.groups ?? []).map((group) => ({ id: group.key, label: group.label })),
    ...(mentions.data?.people ?? []).filter((person) => person.userId !== currentUserId).map((person) => ({ id: person.userId, label: person.displayName ?? person.userId })),
  ], [mentions.data, currentUserId]);
  const channelFiles = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "files", folder ?? "top"],
    queryFn: () => api.channelFiles(selected!.teamId, selected!.channelId, folder), enabled: selected !== null && showFiles });
  const channelFolders = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "folders"],
    queryFn: () => api.channelFolders(selected!.teamId, selected!.channelId), enabled: selected !== null && showFiles });
  // Files and folders chosen to move or copy (T-988): those of the folder that is open.
  const pick = useFilePick(`${selected?.channelId ?? ""}:${folder ?? ""}`, channelFolders.data?.filter((entry) => entry.parentId === folder), channelFiles.data);
  // The Links tab (T-345).
  const channelLinks = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "links"],
    queryFn: () => api.channelLinks(selected!.teamId, selected!.channelId), enabled: selected !== null && showLinks });
  const channelTabs = useQuery({ queryKey: ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "tabs"],
    queryFn: () => api.channelTabs(selected!.teamId, selected!.channelId), enabled: selected !== null });
  const selectedChannelInfo = selected ? locate(selected.teamId, selected.channelId)?.channel : undefined;
  // Who praise in this channel can be for (T-538): its readers — the team, or a private or shared channel's own people.
  const praiseReaders = useQuery({
    queryKey: ["teams", selected?.teamId ?? "none", selected?.channelId ?? "none", "praise-readers"],
    queryFn: async () => selectedChannelInfo?.type === ChannelType.Standard ? api.teamMembers(selected!.teamId) : api.channelMembers(selected!.teamId, selected!.channelId),
    enabled: praiseOpen && selected !== null,
  });
  // Team owners, the channel's owners, and members when the team allows it (T-085).
  const teamAllows = (right: "membersCanEditMessages" | "membersCanDeleteMessages") =>
    !selectedTeam || selectedTeam.myRole === TeamRole.Owner || (selectedTeam.settings[right] ?? true);
  const mayManageTabs = selectedTeam !== undefined && !frozen && (selectedTeam.myRole === TeamRole.Owner
    || selectedChannelInfo?.myChannelRole === ChannelRole.Owner
    || (selectedTeam.myRole === TeamRole.Member && (selectedTeam.settings.membersCanManageTabs ?? true)));
  const tabsKey = ["teams", selected?.teamId ?? "none", "channel", selected?.channelId ?? "none", "tabs"] as const;
  const keepDraft = (at: { teamId: string; channelId: string }, postId: string | null, draft: PostDraft) => {
    const place = locate(at.teamId, at.channelId);
    // Known here at once, so a box opened again before the server answers has it.
    queryClient.setQueryData<ChannelDraft[]>(CHANNEL_DRAFTS_KEY, (current) => {
      const others = (current ?? []).filter((item) => item.channelId !== at.channelId || item.postId !== postId);
      if (isBlank(draft)) return others;
      return [{ ...at, postId, teamName: place?.team.name ?? "", channelName: place?.channel.name ?? "", postTitle: null, subject: draft.subject || null,
        text: draft.text, html: draft.html || null, updatedAt: new Date().toISOString(), files: draft.files, announcementColor: draft.color, banner: draft.banner, alsoIn: draft.alsoIn, repliesLimited: draft.repliesLimited, importance: draft.importance }, ...others];
    });
    void channelDraftsApi.save(at.teamId, at.channelId, postId, draft).catch(() => undefined);
  };
  const channelContent = selected && selectedTeam ? <ChannelView key={selected.channelId} onFilesShown={() => setShowFiles(true)} onLinksShown={() => setShowLinks(true)} onNotesShown={() => setShowNotes(true)}
    onMeetNow={!frozen && canMeetNow ? (title) => void api.meetNow(selected.teamId, selected.channelId, title)
      .then((m) => calls.prepare(m.postId, m.title)).catch(() => undefined) : undefined}
    websiteTabs={channelTabs.data ?? []}
    initialTab={linkedTab.current?.channel === selected.channelId ? linkedTab.current.tab : channelLeftOn(selected.channelId)}
    onTab={(tab) => { keepChannelTab(selected.channelId, tab); linkedTab.current = null; }} postsAsked={postsAsked}
    onCopyTabLink={(tab) => {
      const link = `${window.location.origin}/teams?team=${encodeURIComponent(selected.teamId)}&channel=${encodeURIComponent(selected.channelId)}&tab=${encodeURIComponent(tab)}`;
      void navigator.clipboard?.writeText(link).then(() => message.success(t("posts.tabLinkCopied")), () => message.error(t("teams.channelLinkFailed")));
    }}
    apps={apps.data ?? []}
    canAddWebsite={websiteAllowed}
    appContext={{ user: { displayName: me?.displayName ?? "", loginHint: me?.email ?? null }, tenant: { name: me?.tenantName ?? "" },
      team: { id: selectedTeam.id, name: selectedTeam.name },
      channel: { id: selected.channelId, name: selectedChannelInfo?.name ?? "" } }}
    onWorkflows={!frozen && workflowsAllowed ? () => setWorkflows({ teamId: selected.teamId, channelId: selected.channelId }) : undefined}
    onWebhooks={!frozen && incomingAllowed ? () => setWebhooks({ teamId: selected.teamId, channelId: selected.channelId }) : undefined}
    onAddTab={mayManageTabs && (websiteAllowed || (apps.data ?? []).length > 0) ? async (name, url, appId) => {
      await api.addChannelTab(selected.teamId, selected.channelId, name, url, appId); await queryClient.invalidateQueries({ queryKey: tabsKey }); } : undefined}
    onRenameTab={mayManageTabs ? async (id, name) => { await api.renameChannelTab(selected.teamId, selected.channelId, id, name); await queryClient.invalidateQueries({ queryKey: tabsKey }); } : undefined}
    onRemoveTab={mayManageTabs ? async (id) => { await api.removeChannelTab(selected.teamId, selected.channelId, id); await queryClient.invalidateQueries({ queryKey: tabsKey }); } : undefined}
    calendar={locate(selected.teamId, selected.channelId)?.channel.type === ChannelType.Private ? undefined
      : <ChannelCalendar teamId={selected.teamId} channelId={selected.channelId} timeZone={readerTimeZone()}
        canSchedule={!frozen}
        onJoin={(postId) => void api.joinChannelMeeting(selected.teamId, selected.channelId, postId)
          .then((m) => calls.prepare(m.postId, m.title)).catch(() => undefined)} />}
    notes={<ChannelNotePanel key={selected.channelId} note={channelNote.data} loading={channelNote.isLoading} canEdit={!frozen} nameOf={nameOf} formatTime={formatTime}
      onReload={() => void channelNote.refetch()}
      onSave={async (html, baseVersion) => {
        await api.saveChannelNote(selected.teamId, selected.channelId, html, baseVersion);
        await queryClient.invalidateQueries({ queryKey: noteKey });
      }}
      onLeave={(html, baseVersion) => void api.saveChannelNote(selected.teamId, selected.channelId, html, baseVersion)
        .then(() => queryClient.invalidateQueries({ queryKey: noteKey })).catch(() => undefined)} />}
    links={(showPosts) => <LinksPanel loading={channelLinks.isLoading}
      links={(channelLinks.data ?? []).map((link) => ({ ...link, author: nameOf(link.sentBy), when: formatTime(link.sentAt) }))}
      onShowMessage={(link) => {
        // Back to the posts, the post opened with all its replies, and the message in view.
        const found = channelLinks.data?.find((item) => item.messageId === link.messageId);
        if (!found) return;
        showPosts();
        setOpenPost(found.conversationId);
        window.setTimeout(() => document.querySelector(`[data-message-id="${CSS.escape(found.messageId)}"]`)?.scrollIntoView?.({ block: "center" }), 400);
      }} />}
    files={<ChannelUpload key={selected.channelId} place={{ teamId: selected.teamId, channelId: selected.channelId }} folder={folder} disabled={frozen}>
      <FileTransferBar pick={pick} from={{ teamId: selected.teamId, channelId: selected.channelId }} folder={folder} teams={teams.data ?? []} canMove={!frozen} />
      <ChannelFolders folders={channelFolders.data ?? []} current={folder} onOpen={setFolder} picked={pick.ids} onPick={pick.toggleFolder}
        onCreate={frozen ? undefined : async (name) => {
          await api.createChannelFolder(selected.teamId, selected.channelId, name, folder);
          await channelFolders.refetch();
        }}
        onRename={frozen ? undefined : async (id, name) => {
          await api.renameChannelFolder(selected.teamId, selected.channelId, id, name);
          await channelFolders.refetch();
        }}
        onDelete={frozen ? undefined : async (id) => {
          await api.deleteChannelFolder(selected.teamId, selected.channelId, id);
          await channelFolders.refetch();
        }} />
      {!folder && <ChatRecordings channel={{ teamId: selected.teamId, channelId: selected.channelId }} />}
      <FilesPanel photos={false} loading={channelFiles.isLoading} picked={pick.ids} onPick={pick.toggleFile}
        actions={(file) => {
          // Only files put straight into the tab move, and anyone in the channel adds their versions (T-122); a file sent in a
          // post stays with it and only its sender changes it.
          const item = (channelFiles.data ?? []).find((entry) => entry.fileId === file.fileId);
          const inTab = item?.messageId === null;
          return <>
            {!frozen && inTab && (channelFolders.data ?? []).length > 0
              && <MoveToFolder fileName={file.name} folders={channelFolders.data ?? []} current={folder} onMove={async (target) => {
                await api.moveChannelFile(selected.teamId, selected.channelId, file.fileId, target);
                await channelFiles.refetch();
              }} />}
            <FileVersions fileId={file.fileId} name={file.name} target={{ teamId: selected.teamId, channelId: selected.channelId }}
              canEdit={!frozen && (inTab || item?.sentBy === currentUserId)} onChanged={() => channelFiles.refetch()} />
          </>;
        }}
        files={(channelFiles.data ?? []).map((file) => ({ ...file, author: nameOf(file.sentBy), when: formatTime(file.sentAt) }))} /></ChannelUpload>}
    posts={<ChannelPosts drafts={{
      ready: channelDrafts.isFetchedAfterMount,
      of: (postId) => {
        const found = (channelDrafts.data ?? []).find((draft) => draft.channelId === selected.channelId && draft.postId === postId);
        return found ? { subject: found.subject ?? "", text: found.text, html: found.html ?? "", files: found.files ?? [], color: found.announcementColor,
          banner: found.banner, alsoIn: found.alsoIn ?? [], repliesLimited: found.repliesLimited, importance: found.importance } : null;
      },
      save: (postId, draft) => keepDraft(selected, postId, draft),
    }} newSince={visit?.channelId === selected.channelId ? visit.since : null} layout={locate(selected.teamId, selected.channelId)?.channel.layout === 1 ? "threads" : "posts"} loading={posts.isLoading} nameOf={nameOf} formatTime={formatTime} trustOf={trustOf}
    postLink={(postId, replyId) => `${window.location.origin}/teams?team=${encodeURIComponent(selected.teamId)}&channel=${encodeURIComponent(selected.channelId)}&post=${encodeURIComponent(postId)}${replyId ? `&reply=${encodeURIComponent(replyId)}` : ""}`}
    onMeetInPost={!frozen && canMeetNow ? (postId) => void api.meetInPost(selected.teamId, selected.channelId, postId)
      .then((m) => calls.prepare(m.postId, m.title), (failure: Error) => message.error(failure.message)) : undefined}
    onJoinMeeting={(postId) => void api.joinChannelMeeting(selected.teamId, selected.channelId, postId)
      .then((m) => calls.prepare(m.postId, m.title)).catch(() => undefined)}
    linked={linked} older={windowPost === null ? { more: posts.more, onLoad: posts.older, gap: furtherDown?.postId ?? null } : undefined}
    posts={[...posts.posts, ...(furtherDown ? [furtherDown] : [])].filter((post) => windowPost === null || post.postId === windowPost)
      .map((post) => fullPosts[post.postId] && fullPosts[post.postId]!.replyCount >= post.replyCount ? fullPosts[post.postId]! : post)}
    onOpenInWindow={windowPost === null ? (postId) => popOutChannelPost(selected.teamId, selected.channelId, postId) : undefined}
    // Standard channels without moderation: "anyone can post, react, and reply" (moderation is T-081).
    canPost={windowPost === null && !frozen && (!moderation.data?.enabled || moderation.data.youModerate
      || (moderation.data.everyoneExceptGuestsCanPost && selectedTeam.myRole !== TeamRole.Guest))}
    canReply={!frozen && (!moderation.data?.enabled || moderation.data.youModerate || moderation.data.membersCanReply)}
    newestFirst={newestFirst} onOrderChange={(value) => { setNewestFirst(value); localStorage.setItem("bc.posts.newestFirst", String(value)); }}
    onShowAllReplies={(postId) => void loadFull(postId)}
    otherChannels={list.filter((team) => !team.archived).flatMap((team) => team.channels.filter((channel) => channel.id !== selected.channelId)
      .map((channel) => ({ id: channel.id, label: `${channel.name} · ${team.name}` })))}
    onUpload={(file) => uploadFile({ teamId: selected.teamId, channelId: selected.channelId }, file)}
    cloudFiles={frozen ? undefined : { load: loadCloudFiles,
      copy: async (fileId) => (await api.copyFileToChannel(selected.teamId, selected.channelId, fileId)).id }}
    onSave={async (postId, messageId) => {
      await api.setPostMessageSaved(selected.teamId, selected.channelId, postId, messageId, true);
      await queryClient.invalidateQueries({ queryKey: ["chat", "saved"] });
    }}
    forward={{ onStart: () => setForwardStarted(true),
      targets: chats.isLoading ? [] : [...(chats.data ?? []).filter((chat) => !chat.hasLeft && !chat.externalState && (chatAllowed || chat.type === ConversationType.Self)).map((chat) => ({ id: chat.id,
        title: chat.type === ConversationType.Self ? t("chat.self") : chat.external ? t("chat.externalTitle", { name: chat.title ?? "" }) : chat.title ?? t("chat.conversation") })),
        ...channelTargets(teams.data ?? []).filter((place) => place.id !== `channel:${selected.teamId}:${selected.channelId}`)],
      onSend: async (sources, target, note) => {
        await forwardMessages(sources, target, note, askDlp);
        void message.success(t("chat.forwardSent"));
        void queryClient.invalidateQueries({ queryKey: ["chats"] });
      } }}
    scheduled={{
      items: (scheduledPosts.data ?? []).filter((item) => item.channelId === selected.channelId && (windowPost === null || item.postId === windowPost)),
      onDelete: deleteScheduled,
      ...(frozen ? {} : {
        onSchedule: async (post) => { await scheduledPostsApi.schedule(selected.teamId, selected.channelId, post); void reloadScheduled(); },
        onUpdate: async (id, subject, text, html, sendAt) => { await scheduledPostsApi.update(id, subject, text, html, sendAt); await reloadScheduled(); },
        onSendNow: async (id) => {
          await withDlpReason((reason) => scheduledPostsApi.sendNow(id, reason), askDlp);
          await Promise.all([reloadScheduled(), reloadPost(scheduledPosts.data?.find((item) => item.id === id)?.postId ?? "")]);
        },
      }),
    }}
    postChannels={frozen ? undefined : {
      thisChannel: { id: selected.channelId, label: t("posts.thisChannel") },
      load: async (postId) => (await api.postChannels(selected.teamId, selected.channelId, postId)).map((ref) => ref.channelId),
      save: async (postId, channelIds) => {
        // Shared channels are reached through their host team, as when cross-posting.
        const refs = channelIds.map((channelId) => {
          if (channelId === selected.channelId) return { teamId: selected.teamId, channelId };
          const team = list.find((item) => item.channels.some((channel) => channel.id === channelId))!;
          return { teamId: team.channels.find((channel) => channel.id === channelId)!.hostTeamId ?? team.id, channelId };
        });
        await api.setPostChannels(selected.teamId, selected.channelId, postId, refs);
        await queryClient.invalidateQueries({ queryKey: ["teams"] });
      },
    }}
    mentionItems={mentionItems}
    onPost={async (subject, text, announcementColor, alsoIn, attachmentIds, html, announcementImageId, options) => {
      if (alsoIn.length > 0) {
        // Each channel gets its own post; the server checks every channel before posting any.
        const targets = [selected, ...alsoIn.map((channelId) => {
          const team = list.find((item) => item.channels.some((channel) => channel.id === channelId))!;
          return { teamId: team.channels.find((channel) => channel.id === channelId)!.hostTeamId ?? team.id, channelId };
        })];
        await withMessageId(["posts", targets, subject, text, html, announcementColor, announcementImageId, options], (clientMessageId) => api.crossPost(clientMessageId, targets, subject,
          text, html ?? null, { ...options, ...(announcementColor ? { announcementColor, announcementImageId: announcementImageId ?? null } : {}) }));
        await queryClient.invalidateQueries({ queryKey: ["teams"] });
        return;
      }
      await withMessageId(["post", selected.channelId, subject, text, html, attachmentIds, options], (clientMessageId) => withDlpReason((reason) => api.createPost(selected.teamId,
        selected.channelId, clientMessageId, subject, text, announcementColor, attachmentIds, html ?? null, reason, undefined, announcementImageId ?? null, options), askDlp));
      await posts.changed();
    }}
    currentUserId={currentUserId}
    // Editing and deleting one's posts and replies, as the messaging policy (BUG-133) and the team's settings allow (T-059).
    onEdit={!frozen && canEditSent && teamAllows("membersCanEditMessages") ? async (postId, messageId, text, html, importance) => {
      await withDlpReason((reason) => api.editPostMessage(selected.teamId, selected.channelId, postId, messageId, text, html ?? null, reason, importance), askDlp);
      await reloadPost(postId);
    } : undefined}
    onDelete={!frozen && canDeleteSent && teamAllows("membersCanDeleteMessages") ? async (postId, messageId, deleted) => {
      await api.setPostMessageDeleted(selected.teamId, selected.channelId, postId, messageId, deleted); await reloadPost(postId);
    } : undefined}
    // A team owner deletes others' posts and replies, as the messaging policy allows (T-630).
    onOwnerDelete={ownerDeletes && selectedTeam?.myRole === TeamRole.Owner && !frozen ? async (postId, messageId) => {
      await api.setPostMessageDeleted(selected.teamId, selected.channelId, postId, messageId, true); await reloadPost(postId);
    } : undefined}
    // Bots' posts and replies, as the messaging policy allows (T-631).
    onBotDelete={!frozen && botDeletes && teamAllows("membersCanDeleteMessages") ? async (postId, messageId) => {
      await api.setPostMessageDeleted(selected.teamId, selected.channelId, postId, messageId, true); await reloadPost(postId);
    } : undefined}
    // Read only, as the server has it (BUG-211): no editing, deleting, reacting, pinning or other channels in an archived team or channel.
    onReact={frozen ? undefined : async (postId, messageId, emoji, present) => { await api.reactToPostMessage(selected.teamId, selected.channelId, postId, messageId, emoji, present); await reloadPost(postId); }}
    onCreatePoll={pollsAllowed ? () => setPollOpen(true) : undefined}
    onPraise={() => setPraiseOpen(true)}
    onFollow={async (postId, following) => { await api.followPost(selected.teamId, selected.channelId, postId, following); void queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] }); await reloadPost(postId); }}
    pinnedIds={pinnedIds}
    onPin={!frozen && pins.data?.youMayPin ? async (postId, pinned) => { await api.setPostPinned(selected.teamId, selected.channelId, postId, pinned); await pins.refetch(); } : undefined}
    onReply={async (postId, text, html, alsoToChannel, attachmentIds) => {
      await withMessageId(["reply", postId, text, html, alsoToChannel, attachmentIds], (clientMessageId) => withDlpReason((reason) => api.replyToPost(selected.teamId,
        selected.channelId, postId, clientMessageId, text, html ?? null, reason, alsoToChannel === true, attachmentIds ?? []), askDlp));
      // The reply is in: reading the thread again is not waited for, and its failure is not the reply's (BUG-173).
      void (async () => {
        await reloadPost(postId);
      })().catch(() => undefined);
    }} />} /> : undefined;
  const pollDialog = selected && <>
    <PollDialog open={pollOpen} onClose={() => setPollOpen(false)} onCreate={async (poll) => {
      await pollsApi.createInChannel(selected.teamId, selected.channelId, poll);
      await posts.changed();
    }} />
    {praiseOpen && praiseReaders.isSuccess && <PraiseDialog open people={praiseReaders.data.filter((person) => person.userId !== currentUserId)}
      onClose={() => setPraiseOpen(false)} onSend={async (praise, clientMessageId) => {
        await praiseApi.inChannel(selected.teamId, selected.channelId, praise, clientMessageId);
        await posts.changed();
      }} />}
  </>;

  const channelWithWorkflows = <WorkflowPlaceContext.Provider value={selected && !frozen && workflowsAllowed ? {
    channel: { teamId: selected.teamId, channelId: selected.channelId },
    onCreate: () => setWorkflows({ teamId: selected.teamId, channelId: selected.channelId, fromMessage: true }),
  } : null}>{channelContent}</WorkflowPlaceContext.Provider>;

  if (embedded) {
    const found = locate(embedded.teamId, embedded.channelId);
    return <div className="bc-chat-channel">
      {workflows && <WorkflowsDialog start={workflows.fromMessage ? 3 : 0} target={{ teamId: workflows.teamId, channelId: workflows.channelId }} places={channelTargets(teams.data ?? [])} onClose={() => setWorkflows(null)} />}
    {webhooks && <WebhooksDialog target={webhooks} onClose={() => setWebhooks(null)} />}
      {found && <h2 className="bc-chat-channel-title"># {found.channel.name} <small>{found.team.name}</small></h2>}
      {teams.isLoading ? <p className="bc-chat-status">{t("app.loading")}</p> : found ? channelWithWorkflows : <p className="bc-chat-status">{t("chat.channelGone")}</p>}
      {pollDialog}
    </div>;
  }

  const lostScheduled = (scheduledPosts.data ?? []).filter((item) => item.channelName === null);
  // The channel card (T-739).
  const cardOf = selected ? locate(selected.teamId, selected.channelId) : undefined;
  const channelCard = selected && cardOf ? <ChannelCard key={selected.channelId} teamId={selected.teamId} channelId={selected.channelId}
    channelName={cardOf.channel.name} teamName={cardOf.team.name} lastActivityAt={cardOf.channel.lastActivityAt}
    kind={cardOf.channel.type === ChannelType.Shared ? "shared" : cardOf.channel.type === ChannelType.Private ? "private" : "standard"}
    onNotifications={() => onChannelAction(selected, "notifications")} onCopyLink={() => onChannelAction(selected, "copyLink")}
    onDetails={() => onChannelAction(selected, "details")}
    onLeave={cardOf.channel.type !== ChannelType.Standard && currentUserId ? () => {
      if (!window.confirm(t("teams.leaveChannelConfirm", { name: cardOf.channel.name }))) return;
      void api.removeChannelMember(selected.teamId, selected.channelId, currentUserId).then(async () => { setSelected(null); await refresh(); },
        () => message.error(t("teams.leaveChannelFailed")));
    } : undefined} /> : null;
  return <PersonCardProvider actions={personActions}>
    {workflows && <WorkflowsDialog start={workflows.fromMessage ? 3 : 0} target={{ teamId: workflows.teamId, channelId: workflows.channelId }} places={channelTargets(teams.data ?? [])} onClose={() => setWorkflows(null)} />}
    {webhooks && <WebhooksDialog target={webhooks} onClose={() => setWebhooks(null)} />}
    <TeamsWorkspace teams={summaries} channelContent={<ChannelCardContext.Provider value={channelCard}>{channelWithWorkflows}</ChannelCardContext.Provider>} channelCard={channelCard} selected={selected} onSelect={(selection) => { setPanel(null); setSelected(selection); }}
    unavailable={teams.isError} panel={showExternal && externalCount > 0
      ? <ExternalChannelsPanel channels={externalChannels.data ?? []} formatTime={formatTime} onClose={() => setShowExternal(false)}
        invites={<ExternalTeamInvites invites={externalInvites.data ?? []}
          ownedTeams={list.filter((team) => team.myRole === TeamRole.Owner && !team.sharedOnly).map((team) => ({ id: team.id, name: team.name }))} />} /> : panelView} onTeamAction={onTeamAction} onMoveTeam={onMoveTeam} onMovePinned={onMovePinned} onChannelAction={onChannelAction}
    followed={(showChannel) => <>
      {/* What was scheduled in a channel I no longer read has no other place to say why it was not sent (T-986). */}
      {teams.isSuccess && lostScheduled.length > 0 && <div className="bc-teams-lost"><p>{t("posts.scheduledLost")}</p>
        <ScheduledPosts items={lostScheduled} formatTime={formatTime} onDelete={deleteScheduled} /></div>}
      <FollowedThreads onOpen={(post) => { showChannel(); setPanel(null); setShowExternal(false); setSelected({ teamId: post.teamId, channelId: post.channelId }); setOpenPost(post.postId);
      // Opening the channel reads its replies; when it is open already, opening the post does.
      if (post.unread > 0 && selected?.channelId === post.channelId) void markChannelActivityRead(post.channelId).catch(() => undefined); }} /></>}
    onMarkAllRead={() => void markAllChannelActivityRead().catch(() => undefined)}
    loading={teams.isPending} firstUse={<FirstUse screen="teams" icon={<TeamOutlined />} note={isGuest ? t("firstUse.teamsGuest") : createAllowed ? undefined : t("firstUse.teamsJoin")}>
      {!isGuest && <>{createAllowed && <button type="button" onClick={() => setPanel({ kind: "create" })}>{t("teams.create")}</button>}
        <button type="button" onClick={() => setPanel({ kind: "join" })}>{t("teams.join")}</button></>}</FirstUse>}
    actions={isGuest ? null : <>
      {createAllowed && <button type="button" onClick={() => setPanel({ kind: "create" })}><PlusOutlined aria-hidden="true" />{t("teams.create")}</button>}
      <button type="button" onClick={() => setPanel({ kind: "join" })}><UsergroupAddOutlined aria-hidden="true" />{t("teams.join")}</button>
      <button type="button" onClick={() => { setShowExternal(false); setPanel({ kind: "analytics", teamId: null }); }}><BarChartOutlined aria-hidden="true" />{t("teams.analytics.open")}</button>
      <button type="button" title={t("teams.markAllReadHint")} aria-keyshortcuts="Shift+Enter" onClick={() => void markAllChannelActivityRead().catch(() => undefined)}>
        <CheckOutlined aria-hidden="true" />{t("teams.markAllRead")}</button>
      {externalCount > 0 && <button type="button" onClick={() => { setPanel(null); setShowExternal(true); }}>
        {t("teams.externalOpen", { count: externalCount })}
        {!showExternal && externalChannels.data?.some((c) => c.unread) && <span className="bc-channel-unread" role="img" aria-label={t("teams.unreadMark")} />}</button>}
    </>} />
    {pollDialog}
  </PersonCardProvider>;
}
