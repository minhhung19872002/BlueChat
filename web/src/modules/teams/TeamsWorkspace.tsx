import { useNarrow } from "../../layout/useNarrow";
import { dateFormat } from "../../format";
import { PaneDivider, usePaneWidth } from "../../layout/PaneDivider";
import { SafetyCertificateOutlined, ArrowDownOutlined, BellOutlined, MailOutlined, ClockCircleOutlined, InboxOutlined, InfoCircleOutlined, LinkOutlined, ArrowLeftOutlined, ArrowUpOutlined, AuditOutlined, DeleteOutlined, ShareAltOutlined, DownOutlined, EditOutlined, EyeInvisibleOutlined, EyeOutlined, LockOutlined, PlusOutlined, PushpinOutlined, RightOutlined, SearchOutlined, SettingOutlined, TeamOutlined, UserOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { TeamAvatar } from "./TeamAvatar";
import "./TeamsWorkspace.css";

/** `isPrivate`/`channelOwner`: a private channel, and whether the user owns it (T-071). */
export interface ChannelSummary { id: string; name: string;
  /** A meeting in one of its posts is going on now (T-326). */
  meetingLive?: boolean; description?: string | null; isGeneral?: boolean; hidden?: boolean; pinnedOrder?: number | null; isPrivate?: boolean; channelOwner?: boolean;
  /** A shared channel (T-072); `isPrivate` is also set, since only its own people are in it. */
  isShared?: boolean;
  /** Listed under a team it is shared with: the team it lives in, which selections name. */
  hostTeamId?: string | null;
  /** Archived and read only (T-738). */
  archived?: boolean;
  /** Something new from others, and an unread mention of the user or their tag (T-954). */
  unread?: boolean; mentioned?: boolean }

/** What a channel in the list shows: a mention goes before plain news. The channel that is open shows nothing (T-954). */
const markOf = (channel: ChannelSummary, open: boolean) => open ? null : channel.mentioned ? "mentioned" as const : channel.unread ? "unread" as const : null;

/** A closed team stands for the channels it lists. */
function teamMark(team: TeamSummary, selected: ChannelSelection | null) {
  const marks = team.channels.filter((channel) => !channel.hidden || channel.mentioned).map((channel) => markOf(channel, isSelected(selected, team, channel)));
  return marks.includes("mentioned") ? "mentioned" : marks.includes("unread") ? "unread" : null;
}

function ChannelMark({ mark }: { mark: "mentioned" | "unread" | null }) {
  const { t } = useTranslation();
  if (!mark) return null;
  return mark === "mentioned" ? <span className="bc-channel-mention" role="img" aria-label={t("teams.mentionedMark")}>@</span>
    : <span className="bc-channel-unread" role="img" aria-label={t("teams.unreadMark")} />;
}

/** "If your team name has a red expiration icon next to it, then it'll expire in fewer than 30 days" (T-741). */
export function expiringSoon(expiresAt: string | null | undefined, now = Date.now()): boolean {
  return Boolean(expiresAt) && new Date(expiresAt!).getTime() - now < 30 * 24 * 3600 * 1000;
}

/** The team a listed channel lives in: selections and calls use it. */
export const homeOf = (team: { id: string }, channel: ChannelSummary) => channel.hostTeamId ?? team.id;

const isSelected = (selected: ChannelSelection | null, team: { id: string }, channel: ChannelSummary) =>
  selected?.channelId === channel.id && selected.teamId === homeOf(team, channel);
/** `canEditChannels`/`canDeleteChannels`: what the user may do with this team's channels. */
export interface TeamSummary { id: string; name: string; channels: ChannelSummary[]; canEditChannels?: boolean; canDeleteChannels?: boolean; archived?: boolean; imageKey?: string | null;
  /** The user is only in some of this team's shared channels: no team tools. */
  sharedOnly?: boolean;
  /** May create private channels; and is a team owner (who may delete private channels). */
  canCreatePrivate?: boolean; isOwner?: boolean;
  /** When the team expires (T-741). */
  expiresAt?: string | null;
  /** The team's sensitivity label (T-918), shown on every channel of it. */
  label?: { name: string; description: string | null } | null }
export type TeamAction = "manage" | "addChannel" | "moveUp" | "moveDown" | "allChannels";
export type ChannelAction = "edit" | "delete" | "pin" | "unpin" | "hide" | "show" | "members" | "moderation" | "notifications" | "find" | "copyLink" | "details" | "archive" | "restore" | "email";
export interface ChannelSelection { teamId: string; channelId: string }

interface TeamsWorkspaceProps {
  teams: TeamSummary[];
  /** Marks every channel read (T-319): Shift+Enter while the list has the focus (the button is among the actions). */
  onMarkAllRead?: () => void;
  selected: ChannelSelection | null;
  onSelect?: (selection: ChannelSelection) => void;
  unavailable?: boolean;
  /** The posts the person follows, above the teams (T-955); it calls `showChannel` when it opens one, also in the channel that is
   * already selected, so a phone leaves the list. */
  followed?: (showChannel: () => void) => ReactNode;
  /** Buttons under the heading, such as creating or joining a team. */
  actions?: ReactNode;
  /** What to do while there are no teams (T-995). */
  firstUse?: ReactNode;
  loading?: boolean;
  /** A form shown in place of the channel (create, join, manage). */
  panel?: ReactNode;
  onTeamAction?: (teamId: string, action: TeamAction) => void;
  /** A team dragged onto another takes its place in the user's order (T-075: drag teams "anywhere on your list"). */
  onMoveTeam?: (teamId: string, toTeamId: string) => void;
  /** A pinned channel dragged onto another takes its place in the "Pinned" section (T-075). */
  onMovePinned?: (channelId: string, toChannelId: string) => void;
  onChannelAction?: (selection: ChannelSelection, action: ChannelAction) => void;
  /** What the selected channel shows (its posts); without it the channel shows that its content is not ready. */
  channelContent?: ReactNode;
  /** The selected channel's card, shown while the pointer or focus is on its name (T-739). */
  channelCard?: ReactNode;
}

/** Groups and channels supplied by the caller; no local representation of server state. */
/** The drag data type of a team being moved in the list. */
const TEAM_DRAG = "application/x-bluechat-team";
/** The drag data type of a pinned channel being moved in the "Pinned" section. */
const PIN_DRAG = "application/x-bluechat-pinned-channel";

/** Where Ctrl+Alt+Shift+↑/↓ moves an item of an ordered list: the id it takes the place of, null at an end, undefined for other keys. */
export function moveKey(event: Pick<KeyboardEvent, "ctrlKey" | "altKey" | "shiftKey" | "key">, order: string[], id: string): string | null | undefined {
  if (!event.ctrlKey || !event.altKey || !event.shiftKey || (event.key !== "ArrowUp" && event.key !== "ArrowDown")) return undefined;
  const at = order.indexOf(id);
  const next = at + (event.key === "ArrowUp" ? -1 : 1);
  return at < 0 || next < 0 || next >= order.length ? null : order[next]!;
}

export function TeamsWorkspace({ teams, onMarkAllRead, selected, onSelect, unavailable = false, actions, firstUse, loading = false, followed, panel, onTeamAction, onMoveTeam, onMovePinned, onChannelAction, channelContent, channelCard }: TeamsWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const narrow = useNarrow();
  const first = teams.length === 0 && !unavailable && !loading ? firstUse : null;
  const [filter, setFilter] = useState("");
  const [cardOpen, setCardOpen] = useState(false);
  const [collapsed, setCollapsed] = useState<Set<string>>(() => new Set());
  const [dropOn, setDropOn] = useState<string | null>(null);
  const [mobileDetail, setMobileDetail] = useState(Boolean(selected));
  // Teams whose hidden channels the user asked to see.
  const [showHidden, setShowHidden] = useState<Set<string>>(() => new Set());
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const groups = teams.map((team) => {
    const teamMatches = team.name.toLocaleLowerCase(i18n.language).includes(query);
    return { ...team, channels: teamMatches ? team.channels : team.channels.filter((channel) => channel.name.toLocaleLowerCase(i18n.language).includes(query)), teamMatches };
  }).filter((team) => team.teamMatches || team.channels.length > 0);
  // "Hiding all of the channels in a team will also hide the team" (T-594; Microsoft Support "Show, hide, or favorite a channel in
  // Microsoft Teams", read 2026-12-15): such a team goes to its own section below my other teams.
  const allHidden = (team: (typeof groups)[number]) => !query && team.channels.length > 0 && team.channels.every((channel) => channel.hidden);
  const active = groups.filter((team) => !team.archived && !allHidden(team));
  const hiddenTeams = groups.filter((team) => !team.archived && allHidden(team));
  const archived = groups.filter((team) => team.archived);
  const selectedTeam = teams.find((team) => team.channels.some((channel) => isSelected(selected, team, channel)));
  const selectedChannel = selectedTeam?.channels.find((channel) => isSelected(selected, selectedTeam, channel));
  // Private channels: only their owners edit them; their owners or a team owner delete them.
  const canEditSelected = selectedChannel?.isPrivate ? Boolean(selectedChannel.channelOwner) && !selectedTeam?.archived : Boolean(selectedTeam?.canEditChannels);
  // A channel received from another team is that team's to delete, not the receiving team's owners'.
  const canDeleteSelected = selectedChannel?.isPrivate ? (Boolean(selectedChannel.channelOwner) || (Boolean(selectedTeam?.isOwner) && !selectedChannel.hostTeamId)) && !selectedTeam?.archived
    : Boolean(selectedTeam?.canDeleteChannels);
  // Archive and restore (T-738): team owners for every channel, a private or shared channel's own owners too; never the first channel.
  const canArchiveSelected = Boolean(selectedChannel) && !selectedChannel?.isGeneral && !selectedTeam?.archived
    && (selectedChannel?.isPrivate ? Boolean(selectedChannel.channelOwner) || (Boolean(selectedTeam?.isOwner) && !selectedChannel.hostTeamId) : Boolean(selectedTeam?.isOwner));

  useEffect(() => { if (selected?.channelId) setMobileDetail(true); }, [selected?.teamId, selected?.channelId]);
  useEffect(() => setCardOpen(false), [selected?.channelId]);
  useEffect(() => { if (panel) setMobileDetail(true); }, [panel]);
  // Moving between the parts of a channel, as in chat (T-423; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read
  // 2026-12-14): "Move focus to chat or channel list." Ctrl+L, "Move focus to message pane." Ctrl+M, "Go to compose box." Ctrl+R,
  // "Jump to last read or newest message." Ctrl+J and "Reply to the last message." Alt+Shift+R (the newest post's reply);
  // "React to the last message." Ctrl+Alt+R opens the newest post's reactions (T-424).
  const root = useRef<HTMLDivElement>(null);
  // The list's width (T-439), as in chat (T-417): its own, kept on this device.
  const [listWidth, setListWidth] = usePaneWidth("bc.teams.listWidth");
  const divider = useRef<HTMLDivElement>(null);
  const resetWidth = useRef(() => setListWidth(null));
  resetWidth.current = () => setListWidth(null);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const here = root.current;
      if (!here || event.metaKey) return;
      const detail = here.querySelector<HTMLElement>(".bc-teams-detail");
      const newestPost = () => {
        const posts = [...(detail?.querySelectorAll<HTMLElement>(".bc-post-message[data-root]") ?? [])];
        return (detail?.querySelector(".bc-posts[data-newest-first]") ? posts[0] : posts[posts.length - 1]) ?? null;
      };
      const later = (find: () => HTMLElement | null | undefined) => window.setTimeout(() => find()?.focus(), 50);
      // "Move focus to pane divider." Ctrl+Alt+Enter, "Return pane to the default width." Ctrl+Shift+Enter (T-439).
      if (event.key === "Enter" && !event.defaultPrevented && event.ctrlKey && (event.altKey !== event.shiftKey)) {
        event.preventDefault();
        if (event.altKey) divider.current?.focus();
        else resetWidth.current();
        return;
      }
      if (event.code === "KeyR" && event.altKey && event.shiftKey && !event.ctrlKey) {
        const post = newestPost();
        const reply = post?.closest("li")?.querySelector<HTMLElement>('[data-action="reply"]');
        if (!post || !reply) return;
        event.preventDefault();
        reply.click();
        later(() => post.closest("li")?.querySelector<HTMLElement>(".bc-post-reply [contenteditable=\"true\"]")
          ?? here.querySelector<HTMLElement>(".bc-post-reply [contenteditable=\"true\"]"));
        return;
      }
      if (event.code === "KeyR" && event.ctrlKey && event.altKey && !event.shiftKey) {
        const post = newestPost();
        const button = post?.querySelector<HTMLElement>('[data-action="react"]');
        if (!post || !button) return;
        event.preventDefault();
        post.focus();
        if (button.getAttribute("aria-expanded") !== "true") button.click();
        return;
      }
      // "Open 1st … 9th tab on chat header." Alt+1 … Alt+9, for a channel's tabs too (T-431).
      if (event.altKey && !event.ctrlKey && !event.shiftKey && /^Digit[1-9]$/.test(event.code)) {
        const tab = detail?.querySelectorAll<HTMLElement>(".bc-channel-tabs [role=tab]")[Number(event.code.slice(5)) - 1];
        if (!tab) return;
        event.preventDefault();
        tab.click();
        tab.focus();
        return;
      }
      if (!event.ctrlKey || event.altKey || event.shiftKey) return;
      let target: HTMLElement | null | undefined = null;
      if (event.code === "KeyL") target = here.querySelector<HTMLElement>(".bc-channel-list button[aria-current=\"true\"]") ?? here.querySelector<HTMLElement>(".bc-channel-list button");
      else if (event.code === "KeyM") target = detail?.querySelector<HTMLElement>(".bc-post-message:focus-within") ?? newestPost();
      else if (event.code === "KeyJ") target = newestPost();
      else if (event.code === "KeyR") {
        target = detail?.querySelector<HTMLElement>(".bc-post-new [contenteditable=\"true\"]");
        const start = detail?.querySelector<HTMLElement>(".bc-post-start");
        if (!target && start) {
          event.preventDefault();
          start.click();
          later(() => detail?.querySelector<HTMLElement>(".bc-post-new [contenteditable=\"true\"]"));
          return;
        }
      } else return;
      if (!target) return;
      event.preventDefault();
      target.focus();
      if (event.code === "KeyJ") target.scrollIntoView?.({ block: "nearest" });
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  const refocus = (selector: string) => window.setTimeout(() => root.current?.querySelector<HTMLElement>(selector)?.focus(), 0);
  function toggle(teamId: string) {
    setCollapsed((previous) => { const next = new Set(previous); if (next.has(teamId)) next.delete(teamId); else next.add(teamId); return next; });
  }

  return (
    <div ref={root} style={listWidth === null ? undefined : { ["--bc-teams-list-width" as string]: `${listWidth}rem` }} className={`bc-teams ${mobileDetail && (selectedChannel || panel) ? "bc-teams-detail-open" : ""}`}>
      <aside className="bc-teams-list" aria-label={t("teams.listLabel")} onKeyDown={onMarkAllRead ? (event) => {
        const typing = event.target instanceof HTMLElement && (event.target.matches("input, textarea, select") || event.target.isContentEditable);
        // Shift+Enter (T-319) or "Mark all as read." Shift+Escape (T-408; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14).
        if ((event.key === "Enter" || event.key === "Escape") && event.shiftKey && !event.ctrlKey && !event.altKey && !event.metaKey && !typing) { event.preventDefault(); onMarkAllRead(); }
      } : undefined}>
        <span className="bc-teams-kicker">{t("teams.workspace")}</span><h1>{t("nav.teams")}</h1>
        {!unavailable && actions && <div className="bc-teams-actions">{actions}</div>}
        {unavailable ? <p className="bc-teams-status">{t("teams.unavailable")}</p> : <>
          <label className="bc-teams-search"><SearchOutlined aria-hidden="true" /><span className="bc-teams-sr">{t("teams.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("teams.search")} /></label>
          {!query && followed?.(() => setMobileDetail(true))}
          {!query && (() => {
            const pinned = teams.flatMap((team) => team.channels.filter((channel) => channel.pinnedOrder != null).map((channel) => ({ team, channel })))
              .sort((a, b) => (a.channel.pinnedOrder ?? 0) - (b.channel.pinnedOrder ?? 0));
            return pinned.length > 0 && <>
              <p className="bc-teams-section">{t("teams.pinnedSection")}</p>
              <ul className="bc-channel-list bc-channel-pinned" aria-label={t("teams.pinnedSection")}>{pinned.map(({ team, channel }) => <li key={channel.id} className={dropOn === `pin:${channel.id}` ? "is-drop-target" : undefined}
                draggable={onMovePinned && !query ? true : undefined}
                onDragStart={onMovePinned && !query ? (event) => { event.dataTransfer.setData(PIN_DRAG, channel.id); event.dataTransfer.effectAllowed = "move"; } : undefined}
                onDragOver={onMovePinned && !query ? (event) => { if (event.dataTransfer.types.includes(PIN_DRAG)) { event.preventDefault(); setDropOn(`pin:${channel.id}`); } } : undefined}
                onDragLeave={onMovePinned && !query ? () => setDropOn((current) => current === `pin:${channel.id}` ? null : current) : undefined}
                onDrop={onMovePinned && !query ? (event) => {
                  event.preventDefault();
                  setDropOn(null);
                  const dragged = event.dataTransfer.getData(PIN_DRAG);
                  if (dragged && dragged !== channel.id) onMovePinned(dragged, channel.id);
                } : undefined}>
                <button type="button" className={`${selected?.channelId === channel.id ? "is-selected" : ""}${markOf(channel, selected?.channelId === channel.id) ? " is-unread" : ""}`.trim()} aria-current={selected?.channelId === channel.id ? "true" : undefined}
                  data-pinned-channel={channel.id} onKeyDown={onMovePinned && !query ? (event) => {
                    // "Move the selected chat or channel up/down in the list." Ctrl+Alt+Shift+↑/↓ (T-438; Microsoft Support "Keyboard shortcuts
                    // for Microsoft Teams", read 2026-12-14): a pinned channel, as dragging it; the focus stays on it.
                    const to = moveKey(event, pinned.map((item) => item.channel.id), channel.id);
                    if (to === undefined) return;
                    event.preventDefault();
                    if (to === null) return;
                    onMovePinned(channel.id, to);
                    refocus(`[data-pinned-channel="${channel.id}"]`);
                  } : undefined}
                  onClick={() => { onSelect?.({ teamId: homeOf(team, channel), channelId: channel.id }); setMobileDetail(true); }}>
                  <PushpinOutlined aria-hidden="true" /><span>{channel.name}<small> · {team.name}</small></span><ChannelMark mark={markOf(channel, selected?.channelId === channel.id)} /></button>
              </li>)}</ul>
            </>;
          })()}
          <p className="bc-teams-section">{t("teams.groups")}</p>
          {groups.length === 0 ? (narrow && !query && first) || <p className="bc-teams-status">{loading ? t("app.loading") : query ? t("teams.noResults") : t("empty.teams.title")}</p> : [...active, ...hiddenTeams, ...archived].map((team, index) => {
            const expanded = Boolean(query) || !collapsed.has(team.id);
            const hiddenTeam = hiddenTeams.includes(team);
            const movable = Boolean(onMoveTeam) && !team.sharedOnly && !team.archived && !query && !hiddenTeam;
            return <div key={team.id} className={`bc-team-group${dropOn === team.id ? " is-drop-target" : ""}`} draggable={movable || undefined}
              onDragStart={movable ? (event) => { event.dataTransfer.setData(TEAM_DRAG, team.id); event.dataTransfer.effectAllowed = "move"; } : undefined}
              onDragOver={movable ? (event) => { if (event.dataTransfer.types.includes(TEAM_DRAG)) { event.preventDefault(); setDropOn(team.id); } } : undefined}
              onDragLeave={movable ? () => setDropOn((current) => current === team.id ? null : current) : undefined}
              onDrop={movable ? (event) => {
                event.preventDefault();
                setDropOn(null);
                const dragged = event.dataTransfer.getData(TEAM_DRAG);
                if (dragged && dragged !== team.id) onMoveTeam?.(dragged, team.id);
              } : undefined}>
              {hiddenTeam && index === active.length && <p className="bc-teams-section">{t("teams.hiddenSection")}</p>}
              {team.archived && index === active.length + hiddenTeams.length && <p className="bc-teams-section">{t("teams.archivedSection")}</p>}
              <div className="bc-team-row">
                <button type="button" className="bc-team-heading" onClick={() => toggle(team.id)} disabled={Boolean(query)} aria-expanded={expanded}
                  data-team={team.id} onKeyDown={movable ? (event) => {
                    // The same keys move a team among my teams (T-438), as dragging it or its move buttons.
                    const to = moveKey(event, active.filter((item) => !item.sharedOnly).map((item) => item.id), team.id);
                    if (to === undefined) return;
                    event.preventDefault();
                    if (to === null) return;
                    onMoveTeam?.(team.id, to);
                    refocus(`[data-team="${team.id}"]`);
                  } : undefined}>
                  {expanded ? <DownOutlined aria-hidden="true" /> : <RightOutlined aria-hidden="true" />}<TeamAvatar teamId={team.id} imageKey={team.imageKey} name={team.name} /><strong title={team.name}>{team.name}</strong>{!expanded && <ChannelMark mark={teamMark(team, selected)} />}{team.archived && <span className="bc-team-badge">{t("teams.archivedBadge")}</span>}{team.isOwner && expiringSoon(team.expiresAt) && <span className="bc-team-expiring" role="img"
                    aria-label={t("teams.expiresOn", { date: dateFormat(i18n.language, { dateStyle: "short" }).format(new Date(team.expiresAt!)) })}><ClockCircleOutlined aria-hidden="true" /></span>}{team.sharedOnly && <span className="bc-team-badge">{t("teams.sharedOnlyBadge")}</span>}
                </button>
                {onTeamAction && !team.sharedOnly && (team.canEditChannels || team.canCreatePrivate) && <button type="button" className="bc-team-tool" aria-label={t("teams.addChannelTo", { name: team.name })} onClick={() => onTeamAction(team.id, "addChannel")}><PlusOutlined aria-hidden="true" /></button>}
                {onTeamAction && !team.sharedOnly && !query && !team.archived && !hiddenTeam && index > 0 && <button type="button" className="bc-team-tool" aria-label={t("teams.moveUp", { name: team.name })} onClick={() => onTeamAction(team.id, "moveUp")}><ArrowUpOutlined aria-hidden="true" /></button>}
                {onTeamAction && !team.sharedOnly && !query && !team.archived && index < active.length - 1 && <button type="button" className="bc-team-tool" aria-label={t("teams.moveDown", { name: team.name })} onClick={() => onTeamAction(team.id, "moveDown")}><ArrowDownOutlined aria-hidden="true" /></button>}
                {onTeamAction && !team.sharedOnly && <button type="button" className="bc-team-tool" aria-label={t("teams.manage", { name: team.name })} onClick={() => onTeamAction(team.id, "manage")}><SettingOutlined aria-hidden="true" /></button>}
              </div>
              {expanded && <ul className="bc-channel-list">{team.channels.filter((channel) => !channel.hidden || hiddenTeam || Boolean(query) || showHidden.has(team.id) || selected?.channelId === channel.id).map((channel) => <li key={channel.id}><button type="button" className={`${isSelected(selected, team, channel) ? "is-selected" : ""}${markOf(channel, isSelected(selected, team, channel)) ? " is-unread" : ""}`.trim()} aria-current={isSelected(selected, team, channel) ? "true" : undefined} onClick={() => { onSelect?.({ teamId: homeOf(team, channel), channelId: channel.id }); setMobileDetail(true); }}>{channel.isShared ? <ShareAltOutlined aria-label={t("teams.sharedChannel")} /> : channel.isPrivate ? <LockOutlined aria-label={t("teams.privateChannel")} /> : <span aria-hidden="true">#</span>}{channel.name}<ChannelMark mark={markOf(channel, isSelected(selected, team, channel))} />{channel.meetingLive && <span className="bc-channel-live" role="img" aria-label={t("teams.meetingLive")}><VideoCameraOutlined aria-hidden="true" /></span>}{channel.hidden && <small className="bc-channel-hidden"> {t("teams.hiddenBadge")}</small>}{channel.archived && <span className="bc-channel-archived" role="img" aria-label={t("teams.archivedChannel")}><InboxOutlined aria-hidden="true" /></span>}</button></li>)}</ul>}
              {expanded && !query && !hiddenTeam && team.channels.some((channel) => channel.hidden) && <button type="button" className="bc-channel-more" aria-expanded={showHidden.has(team.id)}
                onClick={() => setShowHidden((previous) => { const next = new Set(previous); if (next.has(team.id)) next.delete(team.id); else next.add(team.id); return next; })}>
                {t(showHidden.has(team.id) ? "teams.hideHidden" : "teams.showHidden", { count: team.channels.filter((channel) => channel.hidden).length })}</button>}
              {/* "Select See all channels to view the team's channels" (T-740). */}
              {expanded && !query && onTeamAction && !team.sharedOnly && <button type="button" className="bc-channel-more" onClick={() => onTeamAction(team.id, "allChannels")}>
                {t("teams.seeAllChannels")}</button>}
            </div>;
          })}
        </>}
      </aside>
      <PaneDivider ref={divider} className="bc-teams-divider" label={t("teams.listWidth")} width={listWidth} onWidth={setListWidth}
        pane={() => root.current?.querySelector<HTMLElement>(".bc-teams-list")} />
      <section className="bc-teams-detail" aria-label={selectedChannel?.name ?? t("shell.content")}>
        {panel ? <div className="bc-teams-panel"><button type="button" className="bc-teams-back" aria-label={t("teams.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button>{panel}</div>
        : selectedTeam && selectedChannel ? <>
          <header className="bc-teams-detail-header"><button type="button" className="bc-teams-back" aria-label={t("teams.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button><TeamAvatar teamId={selectedTeam.id} imageKey={selectedTeam.imageKey} name={selectedTeam.name} /><div className="bc-channel-card-anchor" onMouseEnter={() => setCardOpen(true)} onMouseLeave={() => setCardOpen(false)}
            onFocus={() => setCardOpen(true)} onBlur={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setCardOpen(false); }}
            onKeyDown={(event) => { if (event.key === "Escape") setCardOpen(false); }}>
            <h2 tabIndex={channelCard ? 0 : undefined}>{selectedChannel.name}</h2><p>{selectedTeam.name}</p>{cardOpen && channelCard}</div>
            {selectedTeam.label && <span className="bc-team-label" title={selectedTeam.label.description ?? undefined}><SafetyCertificateOutlined aria-hidden="true" /><span className="bc-teams-sr">{t("teams.labels.label")}: </span>{selectedTeam.label.name}</span>}
            {/* "Open channel details" (T-737). */}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-label={t("teams.openChannelDetails", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "details")}><InfoCircleOutlined aria-hidden="true" /></button>}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-label={t("teams.findInChannel", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "find")}><SearchOutlined aria-hidden="true" /></button>}
            {/* "More team options > Copy link" (T-590; Microsoft Support "Create a link or a code for joining a team in Microsoft Teams", read
                2026-12-15: "The link will be automatically copied to your clipboard. Paste the channel link in a chat or channel conversation"). */}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-label={t("teams.copyChannelLink", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "copyLink")}><LinkOutlined aria-hidden="true" /></button>}
            {/* "More options > Get email address" (T-754). */}
            {onChannelAction && !selectedTeam.archived && <button type="button" className="bc-team-tool" aria-label={t("channelEmail.title", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "email")}><MailOutlined aria-hidden="true" /></button>}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-label={t("teams.channelNotifications", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "notifications")}><BellOutlined aria-hidden="true" /></button>}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-pressed={selectedChannel.pinnedOrder != null} aria-label={t(selectedChannel.pinnedOrder != null ? "teams.unpinChannel" : "teams.pinChannel", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, selectedChannel.pinnedOrder != null ? "unpin" : "pin")}><PushpinOutlined aria-hidden="true" /></button>}
            {onChannelAction && <button type="button" className="bc-team-tool" aria-label={t(selectedChannel.hidden ? "teams.showChannel" : "teams.hideChannel", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, selectedChannel.hidden ? "show" : "hide")}>{selectedChannel.hidden ? <EyeOutlined aria-hidden="true" /> : <EyeInvisibleOutlined aria-hidden="true" />}</button>}
            {onChannelAction && selectedTeam.isOwner && !selectedTeam.archived && !selectedChannel.isPrivate && !selectedChannel.isGeneral && <button type="button" className="bc-team-tool"
              aria-label={t("teams.moderation", { name: selectedChannel.name })} onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "moderation")}><AuditOutlined aria-hidden="true" /></button>}
            {onChannelAction && selectedChannel.isPrivate && <button type="button" className="bc-team-tool" aria-label={t("teams.channelPeople", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "members")}><UserOutlined aria-hidden="true" /></button>}
            {onChannelAction && canEditSelected && <button type="button" className="bc-team-tool" aria-label={t("teams.editChannel", { name: selectedChannel.name })} onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "edit")}><EditOutlined aria-hidden="true" /></button>}
            {onChannelAction && canArchiveSelected && <button type="button" className="bc-team-tool" aria-pressed={selectedChannel.archived === true}
              aria-label={t(selectedChannel.archived ? "teams.unarchiveChannel" : "teams.archiveChannel", { name: selectedChannel.name })}
              onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, selectedChannel.archived ? "restore" : "archive")}><InboxOutlined aria-hidden="true" /></button>}
            {onChannelAction && canDeleteSelected && !selectedChannel.isGeneral && <button type="button" className="bc-team-tool" aria-label={t("teams.deleteChannel", { name: selectedChannel.name })} onClick={() => onChannelAction({ teamId: homeOf(selectedTeam, selectedChannel), channelId: selectedChannel.id }, "delete")}><DeleteOutlined aria-hidden="true" /></button>}
          </header>
          {selectedChannel.archived && <p className="bc-teams-channel-archived" role="status">{t("teams.channelIsArchived")}</p>}
          {selectedChannel.description && <p className="bc-teams-channel-about">{selectedChannel.description}</p>}
          {selectedTeam.archived && <p className="bc-teams-archived" role="status">{t("teams.archivedNotice")}</p>}
          {channelContent ?? <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h3>{t("teams.channelUnavailableTitle")}</h3><p>{t("teams.channelUnavailableBody")}</p></div>}
        </> : (!narrow && first) || <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h2>{unavailable ? t("teams.unavailableTitle") : t("teams.selectTitle")}</h2><p>{unavailable ? t("teams.unavailable") : t("teams.selectBody")}</p></div>}
      </section>
    </div>
  );
}
