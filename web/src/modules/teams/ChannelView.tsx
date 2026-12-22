import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { EditOutlined, LinkOutlined } from "@ant-design/icons";
import type { AppTabInfo } from "../../api/apps";
import { AppTabFrame, type AppTabContext } from "../apps/AppTabFrame";
import "./ChannelPosts.css";

/** A channel's tabs: its posts, the files sent in them (T-083), notes, and tabs of the organisation's apps (D87). Arrow keys move. */
type ChannelTab = "posts" | "files" | "links" | "notes" | "calendar" | `app:${string}`;

export function ChannelView({ posts, files, calendar, links, onLinksShown, notes, onFilesShown, onNotesShown, websiteTabs = [], onAddTab, onRemoveTab, onRenameTab, onMeetNow, onWebhooks, onWorkflows, onTab, postsAsked, initialTab, onCopyTabLink,
  apps = [], canAddWebsite = true, appContext }: {
  posts: ReactNode; files: ReactNode; notes?: ReactNode;
  /** The channel calendar (T-547); none for private channels. */
  calendar?: ReactNode;
  /** The links shared in the channel's posts (T-345). */
  links?: (showPosts: () => void) => ReactNode; onLinksShown?: () => void; onFilesShown?: () => void; onNotesShown?: () => void;
  /** Meet now in this channel (T-146). */
  /** Meet now (T-146), with the name the person gave (null: the channel's name). */
  onMeetNow?: (title: string | null) => void;
  /** Website tabs (T-085): each opens its page in a new browser tab, never inside BlueChat. Tabs with an app are framed (D87). */
  websiteTabs?: { id: string; name: string; url: string; app?: AppTabInfo | null }[];
  /** Adds a website tab (url) or an app's tab (appId, url empty). */
  onAddTab?: (name: string, url: string, appId?: string) => Promise<void>;
  /** The organisation's apps that may be added as tabs. */
  apps?: AppTabInfo[];
  /** The app permission policy allows website tabs. */
  canAddWebsite?: boolean;
  /** What app tabs may read about where they are shown. */
  appContext?: AppTabContext;
  onRemoveTab?: (id: string) => Promise<void>;
  /** Renames a website tab; its address stays. */
  onRenameTab?: (id: string, name: string) => Promise<void>;
  /** My incoming webhooks into this channel (T-210). */
  onWebhooks?: () => void;
  /** My workflows in this channel (T-911). */
  onWorkflows?: () => void;
  /** The tab a link opened (T-591): "files", "notes", "app:<id>"…; posts otherwise. */
  initialTab?: string;
  /** The tab now open, each time one is chosen (T-910). */
  onTab?: (tab: string) => void;
  /** Changes when a post is to be seen (from a link or a notification): the posts tab opens. */
  postsAsked?: number;
  /** Copies a link to a tab (T-591). */
  onCopyTabLink?: (tab: string) => void;
}) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const [meeting, setMeeting] = useState(false);
  const [meetingTitle, setMeetingTitle] = useState("");
  const [tabName, setTabName] = useState("");
  const [tabUrl, setTabUrl] = useState("");
  const [tabApp, setTabApp] = useState(canAddWebsite ? "" : apps[0]?.id ?? "");
  const [tabError, setTabError] = useState<string | null>(null);
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const [tab, setTab] = useState<ChannelTab>(() => (initialTab ?? "posts") as ChannelTab);
  const appTabs = websiteTabs.filter((item) => item.app);
  const sites = websiteTabs.filter((item) => !item.app);
  const tabs: [ChannelTab, string][] = [["posts", t("posts.tabPosts")], ["files", t("posts.tabFiles")],
    ...(links ? [["links", t("chat.tab.links")] as [ChannelTab, string]] : []), ...(notes ? [["notes", t("posts.tabNotes")] as [ChannelTab, string]] : []),
    ...(calendar ? [["calendar", t("posts.calendar")] as [ChannelTab, string]] : []),
    ...appTabs.map((item) => [`app:${item.id}`, item.name] as [ChannelTab, string])];
  const shownApp = tab.startsWith("app:") ? appTabs.find((item) => `app:${item.id}` === tab) : undefined;
  // A tab that is not (or not yet: app tabs load after) in the channel shows the posts, without forgetting the one asked for.
  const current: ChannelTab = tabs.some(([key]) => key === tab) ? tab : "posts";
  const choose = (next: ChannelTab) => { setTab(next); onTab?.(next); if (next === "files") onFilesShown?.(); if (next === "links") onLinksShown?.(); if (next === "notes") onNotesShown?.(); };
  // A linked tab's content loads as when chosen (T-591).
  useEffect(() => { if (initialTab && initialTab !== "posts") choose(initialTab as ChannelTab); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const asked = useRef(postsAsked);
  useEffect(() => { if (asked.current !== postsAsked) { asked.current = postsAsked; choose("posts"); } }, [postsAsked]); // eslint-disable-line react-hooks/exhaustive-deps
  return <>
    <div className="bc-channel-tabs" role="tablist" aria-label={t("posts.tabs")}>
      {tabs.map(([key, label]) => <button key={key} type="button" role="tab" id={`bc-channel-tab-${key}`} aria-selected={current === key} aria-controls={`bc-channel-panel-${key}`}
        tabIndex={current === key ? 0 : -1} onClick={() => choose(key)}
        onContextMenu={onCopyTabLink && key !== "posts" ? (event) => { event.preventDefault(); onCopyTabLink(key); } : undefined}
        onKeyDown={(event) => {
          if (event.key !== "ArrowRight" && event.key !== "ArrowLeft") return;
          const at = tabs.findIndex(([item]) => item === current);
          const next = tabs[(at + (event.key === "ArrowRight" ? 1 : tabs.length - 1)) % tabs.length]![0];
          choose(next);
          document.getElementById(`bc-channel-tab-${next}`)?.focus();
        }}>{label}</button>)}
      {/* "Copy link to tab" (T-591; Microsoft Support "Manage pages and loop components in channels", its search
          summary read 2026-12-15: right-click the page name in the
          channel header, "Copy link to tab"): also by right-clicking a tab. */}
      {onCopyTabLink && current !== "posts" && <button type="button" className="bc-chat-action" aria-label={t("posts.copyTabLink", { name: tabs.find(([key]) => key === current)?.[1] ?? "" })}
        onClick={() => onCopyTabLink(current)}><LinkOutlined aria-hidden="true" /></button>}
      {appTabs.map((item) => (onRenameTab || onRemoveTab) && <span key={item.id} className="bc-channel-site">
        {onRenameTab && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: item.name })}
          onClick={() => { setTabError(null); setRenaming({ id: item.id, name: item.name }); }}><EditOutlined aria-hidden="true" /></button>}
        {onRemoveTab && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: item.name })} onClick={() => void onRemoveTab(item.id)}>×</button>}
      </span>)}
      {sites.map((site) => <span key={site.id} className="bc-channel-site">
        <a href={site.url} target="_blank" rel="noopener noreferrer">{site.name}</a>
        {onRenameTab && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: site.name })}
          onClick={() => { setTabError(null); setRenaming({ id: site.id, name: site.name }); }}><EditOutlined aria-hidden="true" /></button>}
        {onRemoveTab && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: site.name })} onClick={() => void onRemoveTab(site.id)}>×</button>}
      </span>)}
      {onMeetNow && <button type="button" className="bc-channel-meet" aria-expanded={meeting} onClick={() => setMeeting((open) => !open)}>{t("posts.meetNow")}</button>}
      {onWorkflows && <button type="button" className="bc-chat-action" onClick={onWorkflows}>{t("workflows.open")}</button>}
      {onWebhooks && <button type="button" className="bc-chat-action" onClick={onWebhooks}>{t("webhooks.open")}</button>}
      {onAddTab && <button type="button" className="bc-chat-action" aria-label={t("posts.addTab")} aria-expanded={adding} onClick={() => setAdding((open) => !open)}>+</button>}
    </div>
    {meeting && onMeetNow && <form className="bc-channel-addtab" aria-label={t("posts.meetNow")} onSubmit={(event) => {
      event.preventDefault();
      onMeetNow(meetingTitle.trim() || null);
      setMeeting(false);
      setMeetingTitle("");
    }}>
      <input aria-label={t("posts.meetingName")} placeholder={t("posts.meetingNamePlaceholder")} value={meetingTitle} maxLength={256}
        onChange={(event) => setMeetingTitle(event.target.value)} autoFocus />
      <button type="submit" className="bc-people-primary">{t("posts.startMeeting")}</button>
    </form>}
    {renaming && onRenameTab && <form className="bc-channel-addtab" aria-label={t("posts.renameTabTitle")} onSubmit={(event) => {
      event.preventDefault();
      setTabError(null);
      void onRenameTab(renaming.id, renaming.name.trim()).then(() => setRenaming(null))
        .catch((failure: unknown) => setTabError(failure instanceof Error ? failure.message : t("people.failed")));
    }}>
      <input aria-label={t("posts.tabName")} value={renaming.name} maxLength={64} autoFocus
        onChange={(event) => setRenaming({ ...renaming, name: event.target.value })} />
      <button type="submit" className="bc-people-primary" disabled={!renaming.name.trim()}>{t("chat.save")}</button>
      <button type="button" className="bc-chat-action" onClick={() => setRenaming(null)}>{t("posts.cancel")}</button>
      {tabError && <p className="bc-composer-error" role="alert">{tabError}</p>}
    </form>}
    {adding && onAddTab && <form className="bc-channel-addtab" onSubmit={(event) => {
      event.preventDefault();
      setTabError(null);
      void (tabApp ? onAddTab(tabName.trim(), "", tabApp) : onAddTab(tabName.trim(), tabUrl.trim())).then(() => { setAdding(false); setTabName(""); setTabUrl(""); })
        .catch((failure: unknown) => setTabError(failure instanceof Error ? failure.message : t("people.failed")));
    }}>
      <input aria-label={t("posts.tabName")} placeholder={t("posts.tabName")} value={tabName} maxLength={64} onChange={(event) => setTabName(event.target.value)} />
      {apps.length > 0 && <select aria-label={t("posts.tabKind")} value={tabApp} onChange={(event) => {
        setTabApp(event.target.value);
        const chosen = apps.find((item) => item.id === event.target.value);
        if (chosen && !tabName.trim()) setTabName(chosen.name);
      }}>
        {canAddWebsite && <option value="">{t("posts.tabWebsite")}</option>}
        {apps.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}
      </select>}
      {!tabApp && <input aria-label={t("posts.tabUrl")} placeholder="https://" type="url" value={tabUrl} onChange={(event) => setTabUrl(event.target.value)} />}
      <button type="submit" className="bc-people-primary" disabled={!tabName.trim() || (!tabApp && !tabUrl.trim().startsWith("https://"))}>{t("posts.saveTab")}</button>
      {tabError && <p className="bc-composer-error" role="alert">{tabError}</p>}
    </form>}
    <div role="tabpanel" id={`bc-channel-panel-${current}`} aria-labelledby={`bc-channel-tab-${current}`}
      className={current === "posts" ? "bc-channel-panel" : shownApp ? "bc-channel-app" : "bc-channel-files"}>
      {shownApp?.app ? <AppTabFrame key={shownApp.id} name={shownApp.name} app={shownApp.app} context={appContext ?? { user: { displayName: "", loginHint: null }, tenant: { name: "" } }} />
        : current === "posts" ? posts : current === "files" ? files : current === "links" ? links?.(() => choose("posts")) : current === "calendar" ? calendar : notes}
    </div>
  </>;
}
