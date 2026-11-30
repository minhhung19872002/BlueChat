import { useQuery, useQueryClient } from "@tanstack/react-query";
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
  const queryClient = useQueryClient();
  const [notice, setNotice] = useState<string | null>(null);
  const reload = () => queryClient.invalidateQueries({ queryKey: ["files"] });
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
  const where = (id: string) => {
    const hit = hitOf(id);
    if (!hit) return null;
    return hit.channelId && hit.teamId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}&post=${hit.conversationId}`
      : `/chat?c=${hit.conversationId}&s=${hit.sequence}&m=${hit.messageId}`;
  };
  const open = (id: string) => { const path = where(id); if (path) navigate(path); };
  /** A link to the message the file came with; only people who may read it can follow it. */
  const copyLink = async (id: string) => {
    const path = where(id);
    if (!path) return;
    await navigator.clipboard.writeText(window.location.origin + path);
    setNotice(t("files.linkCopied"));
  };
  const rename = async (id: string) => {
    const hit = hitOf(id);
    const name = hit && window.prompt(t("files.renamePrompt"), hit.name);
    if (!hit || !name || name.trim() === hit.name) return;
    try { await api.renameFile(hit.fileId, name.trim()); await reload(); } catch { setNotice(t("files.renameFailed")); }
  };
  const remove = async (id: string) => {
    const hit = hitOf(id);
    if (!hit || !window.confirm(t("files.deleteConfirm", { name: hit.name }))) return;
    await api.deleteFile(hit.fileId);
    setSelectedId(null);
    await reload();
  };
  return <FilesWorkspace files={summaries} selectedId={selectedId} onSelect={setSelectedId} unavailable={files.isError}
    views={<div className="bc-files-views" role="group" aria-label={t("files.views")}>
      {VIEWS.map((item) => <button key={item} type="button" aria-pressed={view === item} onClick={() => { setView(item); setSelectedId(null); }}>{t(`files.view.${item}`)}</button>)}
    </div>}
    actions={(file) => <>
      <button type="button" onClick={() => void download(file.id)}>{t("files.downloadAction")}</button>
      <button type="button" onClick={() => open(file.id)}>{t("files.openWhere")}</button>
      <button type="button" onClick={() => void copyLink(file.id)}>{t("files.copyLink")}</button>
      {view === "sharedByMe" && <button type="button" onClick={() => void rename(file.id)}>{t("files.rename")}</button>}
      {view === "sharedByMe" && <button type="button" onClick={() => void remove(file.id)}>{t("files.delete")}</button>}
      {notice && <p role="status">{notice}</p>}
    </>} />;
}
