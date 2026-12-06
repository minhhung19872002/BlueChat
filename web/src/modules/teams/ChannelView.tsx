import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { EditOutlined } from "@ant-design/icons";
import "./ChannelPosts.css";

/** A channel's tabs: its posts and the files sent in them (T-083). Arrow keys move between tabs. */
type ChannelTab = "posts" | "files" | "notes";

export function ChannelView({ posts, files, notes, onFilesShown, onNotesShown, websiteTabs = [], onAddTab, onRemoveTab, onRenameTab, onMeetNow, onWebhooks }: {
  posts: ReactNode; files: ReactNode; notes?: ReactNode; onFilesShown?: () => void; onNotesShown?: () => void;
  /** Meet now in this channel (T-146). */
  /** Meet now (T-146), with the name the person gave (null: the channel's name). */
  onMeetNow?: (title: string | null) => void;
  /** Website tabs (T-085): each opens its page in a new browser tab, never inside BlueChat. */
  websiteTabs?: { id: string; name: string; url: string }[];
  onAddTab?: (name: string, url: string) => Promise<void>;
  onRemoveTab?: (id: string) => Promise<void>;
  /** Renames a website tab; its address stays. */
  onRenameTab?: (id: string, name: string) => Promise<void>;
  /** My incoming webhooks into this channel (T-210). */
  onWebhooks?: () => void;
}) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const [meeting, setMeeting] = useState(false);
  const [meetingTitle, setMeetingTitle] = useState("");
  const [tabName, setTabName] = useState("");
  const [tabUrl, setTabUrl] = useState("");
  const [tabError, setTabError] = useState<string | null>(null);
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const [tab, setTab] = useState<ChannelTab>("posts");
  const tabs: [ChannelTab, string][] = [["posts", t("posts.tabPosts")], ["files", t("posts.tabFiles")], ...(notes ? [["notes", t("posts.tabNotes")] as [ChannelTab, string]] : [])];
  const choose = (next: ChannelTab) => { setTab(next); if (next === "files") onFilesShown?.(); if (next === "notes") onNotesShown?.(); };
  return <>
    <div className="bc-channel-tabs" role="tablist" aria-label={t("posts.tabs")}>
      {tabs.map(([key, label]) => <button key={key} type="button" role="tab" id={`bc-channel-tab-${key}`} aria-selected={tab === key} aria-controls={`bc-channel-panel-${key}`}
        tabIndex={tab === key ? 0 : -1} onClick={() => choose(key)}
        onKeyDown={(event) => {
          if (event.key !== "ArrowRight" && event.key !== "ArrowLeft") return;
          const at = tabs.findIndex(([item]) => item === tab);
          const next = tabs[(at + (event.key === "ArrowRight" ? 1 : tabs.length - 1)) % tabs.length]![0];
          choose(next);
          document.getElementById(`bc-channel-tab-${next}`)?.focus();
        }}>{label}</button>)}
      {websiteTabs.map((site) => <span key={site.id} className="bc-channel-site">
        <a href={site.url} target="_blank" rel="noopener noreferrer">{site.name}</a>
        {onRenameTab && <button type="button" className="bc-chat-action" aria-label={t("posts.renameTab", { name: site.name })}
          onClick={() => { setTabError(null); setRenaming({ id: site.id, name: site.name }); }}><EditOutlined aria-hidden="true" /></button>}
        {onRemoveTab && <button type="button" className="bc-chat-action" aria-label={t("posts.removeTab", { name: site.name })} onClick={() => void onRemoveTab(site.id)}>×</button>}
      </span>)}
      {onMeetNow && <button type="button" className="bc-channel-meet" aria-expanded={meeting} onClick={() => setMeeting((open) => !open)}>{t("posts.meetNow")}</button>}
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
      <button type="submit" className="bc-people-primary" disabled={!renaming.name.trim()}>{t("posts.saveTab")}</button>
      <button type="button" className="bc-chat-action" onClick={() => setRenaming(null)}>{t("posts.cancel")}</button>
      {tabError && <p className="bc-composer-error" role="alert">{tabError}</p>}
    </form>}
    {adding && onAddTab && <form className="bc-channel-addtab" onSubmit={(event) => {
      event.preventDefault();
      setTabError(null);
      void onAddTab(tabName.trim(), tabUrl.trim()).then(() => { setAdding(false); setTabName(""); setTabUrl(""); })
        .catch((failure: unknown) => setTabError(failure instanceof Error ? failure.message : t("people.failed")));
    }}>
      <input aria-label={t("posts.tabName")} placeholder={t("posts.tabName")} value={tabName} maxLength={64} onChange={(event) => setTabName(event.target.value)} />
      <input aria-label={t("posts.tabUrl")} placeholder="https://" type="url" value={tabUrl} onChange={(event) => setTabUrl(event.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={!tabName.trim() || !tabUrl.trim().startsWith("https://")}>{t("posts.saveTab")}</button>
      {tabError && <p className="bc-composer-error" role="alert">{tabError}</p>}
    </form>}
    <div role="tabpanel" id={`bc-channel-panel-${tab}`} aria-labelledby={`bc-channel-tab-${tab}`} className={tab === "posts" ? "bc-channel-panel" : "bc-channel-files"}>
      {tab === "posts" ? posts : tab === "files" ? files : notes}
    </div>
  </>;
}
