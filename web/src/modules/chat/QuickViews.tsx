import { DeleteOutlined, ArrowDownOutlined, ArrowUpOutlined, DownOutlined, EyeOutlined, RightOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import type { ChannelDraft } from "../../api/channelDrafts";
import { ActivityKind, ReminderStatus, isFollowedActivity, type ActivityEntry, type Draft, type UserEvent, type UserSettings } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { activityTarget } from "../../api/activityTarget";
import { useReminders } from "./Reminders";

/**
 * Quick views at the top of the chat list (T-047). Microsoft Support "Explore the new chat and channels experience in Microsoft Teams"
 * (read 2026-12-13): Quick views "help you find messages that need your attention, such as @mentions or Followed threads"; "Always",
 * "When unread", "Hide"; "Drag sections in Quick views to rearrange". MC1234574: by default a view appears "only when a user has at least
 * one message associated with that view"; "Saved" shows always or is hidden; the section is collapsible and its header is bold "when any
 * quick view contains unread messages". Drafts (T-029) and Reminders (T-046) are quick views here too.
 */
export const QUICK_VIEWS = ["mentions", "tagMentions", "followed", "drafts", "saved", "reminders", "discover"] as const;
export type QuickView = (typeof QUICK_VIEWS)[number];
type Mode = "auto" | "always" | "unread" | "hide";

/** Views without an unread state offer no "When unread"; Saved has no "when it has messages" either (MC1234574: always or hidden). */
const MODES: Record<QuickView, Mode[]> = {
  mentions: ["auto", "always", "unread", "hide"], tagMentions: ["auto", "always", "unread", "hide"], followed: ["auto", "always", "unread", "hide"],
  reminders: ["auto", "always", "unread", "hide"], drafts: ["auto", "always", "hide"], saved: ["always", "hide"],
  // Discover (T-840): shown until hidden ("Hover over Discover and select More options > Hide").
  discover: ["always", "hide"],
};

const MENTION_KINDS: number[] = [ActivityKind.Mention, ActivityKind.TeamMention, ActivityKind.ChannelMention, ActivityKind.TagMention, ActivityKind.EveryoneMention];

export function modeOf(settings: Pick<UserSettings, "quickViews">, view: QuickView): Mode {
  const mode = settings.quickViews?.[view];
  return mode && MODES[view].includes(mode) ? mode : MODES[view][0]!;
}

export function orderOf(settings: Pick<UserSettings, "quickViewOrder">): QuickView[] {
  const chosen = (settings.quickViewOrder ?? []).filter((view): view is QuickView => (QUICK_VIEWS as readonly string[]).includes(view));
  return [...chosen, ...QUICK_VIEWS.filter((view) => !chosen.includes(view))];
}

/** Whether a view shows in the section, from its mode, whether it has anything and whether any of it is unread. */
export function shows(mode: Mode, has: boolean, unread: number): boolean {
  return mode === "always" || (mode === "auto" && has) || (mode === "unread" && unread > 0);
}

interface Counts { has: boolean; unread: number }

const NO_DRAFTS: ChannelDraft[] = [];

/** What each view holds, from the feed, followed posts, drafts and reminders, kept fresh by the person's events. */
function useCounts(drafts: Draft[], channelDrafts: ChannelDraft[]): Record<QuickView, Counts> {
  const queryClient = useQueryClient();
  const feed = useQuery({ queryKey: ["activity"], queryFn: api.activity });
  const followed = useQuery({ queryKey: ["me", "followed-posts"], queryFn: api.followedPosts });
  const reminders = useReminders();
  useEffect(() => onEvent((event: UserEvent) => {
    if (isFollowedActivity(event)) void queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] });
    if (event.type !== "activity.new") return;
    void queryClient.invalidateQueries({ queryKey: ["activity"] });
    void queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] });
  }), [queryClient]);
  return useMemo(() => {
    const entries = feed.data ?? [];
    const mentions = entries.filter((entry) => MENTION_KINDS.includes(entry.kind));
    const tags = entries.filter((entry) => entry.kind === ActivityKind.TagMention);
    const posts = followed.data ?? [];
    const list = reminders.data ?? [];
    return {
      mentions: { has: mentions.length > 0, unread: mentions.filter((entry) => !entry.read).length },
      tagMentions: { has: tags.length > 0, unread: tags.filter((entry) => !entry.read).length },
      followed: { has: posts.length > 0, unread: posts.reduce((sum, post) => sum + post.unread, 0) },
      drafts: { has: channelDrafts.length > 0 || drafts.some((draft) => draft.text.trim()), unread: 0 },
      saved: { has: true, unread: 0 },
      discover: { has: true, unread: 0 },
      reminders: { has: list.some((item) => item.status !== ReminderStatus.Completed), unread: list.filter((item) => item.status === ReminderStatus.Due).length },
    };
  }, [drafts, channelDrafts, feed.data, followed.data, reminders.data]);
}

/** The Quick views section: its views, collapsing, and the choice of what shows and in which order. */
export function QuickViewsSection({ selected, onSelect, drafts, channelDrafts = NO_DRAFTS }: { channelDrafts?: ChannelDraft[]; selected: QuickView | null; onSelect: (view: QuickView | null) => void; drafts: Draft[] }) {
  const { t } = useTranslation();
  // Before the settings have loaded, every view follows its default.
  const settings: Partial<UserSettings> = useSession((state) => state.settings) ?? {};
  const setSettings = useSession((state) => state.setSettings);
  const counts = useCounts(drafts, channelDrafts);
  const [managing, setManaging] = useState(false);
  const order = orderOf(settings);
  const collapsed = settings.quickViewsCollapsed ?? false;
  const anyUnread = QUICK_VIEWS.some((view) => modeOf(settings, view) !== "hide" && counts[view].unread > 0);
  const save = (values: Partial<UserSettings>) => {
    const next = { ...settings, ...values } as UserSettings;
    setSettings(next);
    void api.saveSettings(next).then(setSettings).catch(() => undefined);
  };
  const move = (view: QuickView, by: number) => {
    const next = [...order];
    const at = next.indexOf(view);
    const to = at + by;
    if (to < 0 || to >= next.length) return;
    [next[at], next[to]] = [next[to]!, next[at]!];
    save({ quickViewOrder: next });
  };
  // Dragging a view onto another puts it there (T-047, "drag to reorder"); the arrows above stay for the keyboard.
  const [dragging, setDragging] = useState<QuickView | null>(null);
  const place = (view: QuickView, onto: QuickView) => {
    if (view === onto) return;
    const next = order.filter((item) => item !== view);
    next.splice(order.indexOf(onto), 0, view);
    save({ quickViewOrder: next });
  };
  const dragProps = (view: QuickView) => ({
    draggable: true,
    onDragStart: (event: React.DragEvent) => { setDragging(view); event.dataTransfer?.setData("text/plain", view); },
    onDragOver: (event: React.DragEvent) => { if (dragging) event.preventDefault(); },
    onDrop: (event: React.DragEvent) => { event.preventDefault(); if (dragging) place(dragging, view); setDragging(null); },
    onDragEnd: () => setDragging(null),
  });
  const visible = order.filter((view) => view === selected || shows(modeOf(settings, view), counts[view].has, counts[view].unread));

  return <div className="bc-quick-views" role="group" aria-label={t("quickViews.title")}>
    <div className="bc-quick-views-head">
      <button type="button" className={`bc-chat-filter bc-quick-views-toggle${anyUnread ? " bc-quick-views-unread" : ""}`} aria-expanded={!collapsed}
        onClick={() => save({ quickViewsCollapsed: !collapsed })}>
        {collapsed ? <RightOutlined aria-hidden="true" /> : <DownOutlined aria-hidden="true" />} {t("quickViews.title")}
      </button>
      <button type="button" className="bc-chat-action" aria-label={t("quickViews.customize")} aria-expanded={managing}
        onClick={() => setManaging((open) => !open)}><EyeOutlined aria-hidden="true" /></button>
    </div>
    {managing && <div className="bc-quick-views-manage" role="group" aria-label={t("quickViews.customize")}>
      {order.map((view, index) => <div className="bc-quick-views-row" key={view} {...dragProps(view)}>
        <label htmlFor={`bc-qv-${view}`}>{t(`quickViews.view.${view}`)}</label>
        <select id={`bc-qv-${view}`} value={modeOf(settings, view)}
          onChange={(event) => save({ quickViews: { ...(settings.quickViews ?? {}), [view]: event.target.value as Mode } })}>
          {MODES[view].map((mode) => <option key={mode} value={mode}>{t(`quickViews.mode.${mode}`)}</option>)}
        </select>
        <button type="button" className="bc-chat-action" disabled={index === 0} aria-label={t("quickViews.moveUp", { name: t(`quickViews.view.${view}`) })}
          onClick={() => move(view, -1)}><ArrowUpOutlined aria-hidden="true" /></button>
        <button type="button" className="bc-chat-action" disabled={index === order.length - 1} aria-label={t("quickViews.moveDown", { name: t(`quickViews.view.${view}`) })}
          onClick={() => move(view, 1)}><ArrowDownOutlined aria-hidden="true" /></button>
      </div>)}
    </div>}
    {!collapsed && <div className="bc-quick-views-list">
      {visible.map((view) => <button key={view} type="button" {...dragProps(view)} className={`bc-chat-filter${counts[view].unread > 0 ? " bc-quick-views-unread" : ""}`}
        aria-pressed={selected === view} onClick={() => onSelect(selected === view ? null : view)}>
        {t(`quickViews.view.${view}`)}
        {counts[view].unread > 0 && <span className="bc-reminder-badge" aria-label={t("quickViews.unread", { count: counts[view].unread })}>{counts[view].unread}</span>}
      </button>)}
    </div>}
  </div>;
}

/** The mentions of the person (all, or tag mentions only), opened where they happened and marked read. */
export function MentionsPanel({ tagsOnly = false }: { tagsOnly?: boolean }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const feed = useQuery({ queryKey: ["activity"], queryFn: api.activity });
  const entries = (feed.data ?? []).filter((entry: ActivityEntry) => tagsOnly ? entry.kind === ActivityKind.TagMention : MENTION_KINDS.includes(entry.kind));
  if (feed.isLoading) return <p className="bc-chat-status">{t("app.loading")}</p>;
  if (entries.length === 0) return <p className="bc-chat-status">{t(tagsOnly ? "quickViews.emptyTagMentions" : "quickViews.emptyMentions")}</p>;
  return <div className="bc-chat-saved" aria-label={t(tagsOnly ? "quickViews.view.tagMentions" : "quickViews.view.mentions")}>
    {entries.map((entry) => <div className="bc-chat-saved-item" key={entry.id}>
      <button type="button" className={`bc-chat-conversation${entry.read ? "" : " bc-quick-views-unread"}`} onClick={() => {
        if (!entry.read) void api.activityRead(entry.id, true).then(() => queryClient.invalidateQueries({ queryKey: ["activity"] }));
        const target = activityTarget(entry);
        if (target) navigate(target);
      }}>
        <span className="bc-chat-conversation-copy"><strong>{entry.actorName ?? t("posts.someone")}{entry.place ? ` · ${entry.place}` : ""}</strong>
          <span>{entry.preview ?? ""}</span></span>
      </button>
    </div>)}
  </div>;
}

/** Channel posts the person follows, newest activity first, with their unread replies. */
export function FollowedPanel() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const followed = useQuery({ queryKey: ["me", "followed-posts"], queryFn: api.followedPosts });
  const posts = followed.data ?? [];
  if (followed.isLoading) return <p className="bc-chat-status">{t("app.loading")}</p>;
  if (posts.length === 0) return <p className="bc-chat-status">{t("quickViews.emptyFollowed")}</p>;
  return <div className="bc-chat-saved" aria-label={t("quickViews.view.followed")}>
    {posts.map((post) => <div className="bc-chat-saved-item" key={post.postId}>
      <button type="button" className={`bc-chat-conversation${post.unread > 0 ? " bc-quick-views-unread" : ""}`}
        onClick={() => navigate(`/teams?team=${post.teamId}&channel=${post.channelId}&post=${post.postId}`)}>
        <span className="bc-chat-conversation-copy"><strong>{post.subject || post.text}</strong>
          <span>{post.channelName} · {post.teamName}{post.unread > 0 ? ` · ${t("quickViews.newReplies", { count: post.unread })}` : ""}</span></span>
      </button>
    </div>)}
  </div>;
}

/** Chats and channels with a message being written and not sent yet (T-029, T-943): open one to go on writing or send it, or throw it away. */
export function DraftsPanel({ drafts, channelDrafts = NO_DRAFTS, titleOf, onOpen, onDiscard, onDiscardChannel }: {
  channelDrafts?: ChannelDraft[]; onDiscard?: (conversationId: string) => void; onDiscardChannel?: (draft: ChannelDraft) => void; drafts: Draft[]; titleOf: (conversationId: string) => string; onOpen: (conversationId: string) => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const list = [
    ...drafts.filter((draft) => draft.text.trim()).map((draft) => ({ key: draft.conversationId, at: draft.updatedAt, title: titleOf(draft.conversationId), text: draft.text.trim(),
      open: () => onOpen(draft.conversationId), discard: onDiscard && (() => onDiscard(draft.conversationId)) })),
    ...channelDrafts.map((draft) => ({ key: `${draft.channelId}:${draft.postId ?? ""}`, at: draft.updatedAt, title: `${draft.channelName} · ${draft.teamName}`,
      text: [draft.postId ? t("quickViews.replyDraft", { post: draft.postTitle ?? "" }) : t("quickViews.postDraft"), draft.subject, draft.text.trim(),
        draft.files?.map((file) => file.name).join(", ")].filter(Boolean).join(" · "),
      open: () => navigate(`/teams?team=${draft.teamId}&channel=${draft.channelId}${draft.postId ? `&post=${draft.postId}` : ""}`),
      discard: onDiscardChannel && (() => onDiscardChannel(draft)) })),
  ].sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  if (list.length === 0) return <p className="bc-chat-status">{t("quickViews.emptyDrafts")}</p>;
  return <div className="bc-chat-saved" aria-label={t("quickViews.view.drafts")}>
    {list.map((draft) => <div className="bc-chat-saved-item" key={draft.key}>
      <button type="button" className="bc-chat-conversation" onClick={draft.open}>
        <span className="bc-chat-conversation-copy"><strong>{draft.title}</strong><span>{draft.text}</span></span>
      </button>
      {draft.discard && <button type="button" className="bc-chat-action" aria-label={t("quickViews.discardDraft", { name: draft.title })} title={t("posts.discardDraft")}
        onClick={draft.discard}><DeleteOutlined aria-hidden="true" /></button>}
    </div>)}
  </div>;
}
