import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import "./ChannelPosts.css";

/** A channel's tabs: its posts and the files sent in them (T-083). Arrow keys move between tabs. */
type ChannelTab = "posts" | "files" | "notes";

export function ChannelView({ posts, files, notes, onFilesShown, onNotesShown }: {
  posts: ReactNode; files: ReactNode; notes?: ReactNode; onFilesShown?: () => void; onNotesShown?: () => void;
}) {
  const { t } = useTranslation();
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
    </div>
    <div role="tabpanel" id={`bc-channel-panel-${tab}`} aria-labelledby={`bc-channel-tab-${tab}`} className={tab === "posts" ? "bc-channel-panel" : "bc-channel-files"}>
      {tab === "posts" ? posts : tab === "files" ? files : notes}
    </div>
  </>;
}
