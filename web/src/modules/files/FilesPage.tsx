import { useQuery } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import { fileObjectUrl } from "../../api/tus";
import { FilesWorkspace, type FileSummary } from "./FilesWorkspace";

const VIEWS = ["recent", "sharedByMe", "inTeams"] as const;
type View = (typeof VIEWS)[number];

/** The Files screen (spec 8.7): recent files, files I shared, files in my teams; each downloads or opens where it was sent. */
export default function FilesPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [view, setView] = useState<View>("recent");
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const files = useQuery({ queryKey: ["files", "overview", view], queryFn: () => api.filesOverview(view) });
  const hits = useMemo(() => files.data ?? [], [files.data]);
  const summaries: FileSummary[] = useMemo(() => hits.map((hit) => ({
    id: `${hit.fileId}:${hit.messageId}`, name: hit.name, sizeBytes: hit.size, updatedAt: hit.sentAt, location: hit.place ?? t("files.chat"),
  })), [hits, t]);
  const hitOf = (id: string) => hits.find((hit) => `${hit.fileId}:${hit.messageId}` === id);
  const download = async (id: string) => {
    const hit = hitOf(id);
    if (!hit) return;
    const url = await fileObjectUrl(hit.fileId);
    const link = document.createElement("a");
    link.href = url;
    link.download = hit.name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
  };
  const open = (id: string) => {
    const hit = hitOf(id);
    if (!hit) return;
    navigate(hit.channelId && hit.teamId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}&post=${hit.conversationId}`
      : `/chat?c=${hit.conversationId}&s=${hit.sequence}&m=${hit.messageId}`);
  };
  return <FilesWorkspace files={summaries} selectedId={selectedId} onSelect={setSelectedId} unavailable={files.isError}
    views={<div className="bc-files-views" role="group" aria-label={t("files.views")}>
      {VIEWS.map((item) => <button key={item} type="button" aria-pressed={view === item} onClick={() => { setView(item); setSelectedId(null); }}>{t(`files.view.${item}`)}</button>)}
    </div>}
    actions={(file) => <>
      <button type="button" onClick={() => void download(file.id)}>{t("files.downloadAction")}</button>
      <button type="button" onClick={() => open(file.id)}>{t("files.openWhere")}</button>
    </>} />;
}
