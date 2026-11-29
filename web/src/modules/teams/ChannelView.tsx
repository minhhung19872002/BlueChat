import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import "./ChannelPosts.css";

/** A channel's tabs: its posts and the files sent in them (T-083). Arrow keys move between tabs. */
export function ChannelView({ posts, files, onFilesShown }: { posts: ReactNode; files: ReactNode; onFilesShown?: () => void }) {
  const { t } = useTranslation();
  const [tab, setTab] = useState<"posts" | "files">("posts");
  const tabs = [["posts", t("posts.tabPosts")], ["files", t("posts.tabFiles")]] as const;
  const choose = (next: "posts" | "files") => { setTab(next); if (next === "files") onFilesShown?.(); };
  return <>
    <div className="bc-channel-tabs" role="tablist" aria-label={t("posts.tabs")}>
      {tabs.map(([key, label]) => <button key={key} type="button" role="tab" id={`bc-channel-tab-${key}`} aria-selected={tab === key} aria-controls={`bc-channel-panel-${key}`}
        tabIndex={tab === key ? 0 : -1} onClick={() => choose(key)}
        onKeyDown={(event) => {
          if (event.key !== "ArrowRight" && event.key !== "ArrowLeft") return;
          const next = tab === "posts" ? "files" : "posts";
          choose(next);
          document.getElementById(`bc-channel-tab-${next}`)?.focus();
        }}>{label}</button>)}
    </div>
    <div role="tabpanel" id={`bc-channel-panel-${tab}`} aria-labelledby={`bc-channel-tab-${tab}`} className={tab === "files" ? "bc-channel-files" : "bc-channel-panel"}>
      {tab === "posts" ? posts : files}
    </div>
  </>;
}
