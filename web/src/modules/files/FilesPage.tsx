import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { api } from "../../api/client";
import { previewUrl } from "../../api/filePreview";
import { withDlpReason } from "../../api/dlp";
import { ApiError } from "../../api/errors";
import { fileObjectUrl, fileText } from "../../api/tus";

/** Text files shown in place (T-121): small ones, as plain text. */
const TEXT_PREVIEW = /\.(txt|csv|md|log|json)$/i;
const TEXT_PREVIEW_MAX = 256 * 1024;
/** Larger files are downloaded rather than loaded into the page. */
const MEDIA_PREVIEW_MAX = 100 * 1024 * 1024;
import { FilesWorkspace, type FileSummary } from "./FilesWorkspace";
import { FileVersions } from "./FileVersions";
import { askDlpReason } from "./askDlpReason";
import { MarkdownDocument, besideKind } from "../chat/FileBeside";
import { FILE_VIEWS, type FileView } from "./views";
import { downloadFile } from "../../store/downloads";

const VIEWS = FILE_VIEWS;
type View = FileView;

/** The Files screen (spec 8.7): recent files, files I shared, files in my teams; each downloads or opens where it was sent. */
export default function FilesPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [view, setView] = useState<View>("recent");
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const files = useQuery({ queryKey: ["files", "overview", view], queryFn: () => api.filesOverview(view) });
  const queryClient = useQueryClient();
  const [notice, setNotice] = useState<string | null>(null);
  const [preview, setPreview] = useState<{ id: string; text: string } | null>(null);
  /** Images, PDF, video and audio the server marked safe to show (T-121), loaded when asked, released when closed. */
  const [media, setMedia] = useState<{ id: string; url: string; type: string } | null>(null);
  useEffect(() => () => { if (media) URL.revokeObjectURL(media.url); }, [media]);
  const showMedia = async (id: string) => {
    const hit = hitOf(id);
    if (!hit?.contentType) return;
    try { setMedia({ id, url: await fileObjectUrl(hit.fileId), type: hit.contentType }); } catch { setNotice(t("files.previewFailed")); }
  };
  const previewable = (id: string) => {
    const hit = hitOf(id);
    return !!hit?.inline && !!hit.contentType && /^(image|video|audio)\/|^application\/pdf$/.test(hit.contentType) && hit.size <= MEDIA_PREVIEW_MAX;
  };
  const showText = async (id: string) => {
    const hit = hitOf(id);
    if (!hit) return;
    try { setPreview({ id, text: await fileText(hit.fileId, TEXT_PREVIEW_MAX) }); } catch { setNotice(t("files.previewFailed")); }
  };
  const reload = () => queryClient.invalidateQueries({ queryKey: ["files"] });
  // Narrow the files shared with me to one person's (T-362); the choice resets with the view.
  const [sharer, setSharer] = useState("");
  const sharers = useMemo(() => {
    const people = new Map<string, string>();
    for (const hit of files.data ?? []) if (hit.senderId) people.set(hit.senderId, hit.senderName ?? hit.senderId);
    return [...people].sort((a, b) => a[1].localeCompare(b[1]));
  }, [files.data]);
  const hits = useMemo(() => (files.data ?? []).filter((hit) => view !== "sharedWithMe" || !sharer || hit.senderId === sharer), [files.data, view, sharer]);
  const summaries: FileSummary[] = useMemo(() => hits.map((hit) => ({
    id: `${hit.fileId}:${hit.messageId}`, name: hit.name, sizeBytes: hit.size, updatedAt: hit.sentAt, location: hit.place ?? t("files.chat"),
    thumbnail: hit.inline && /^(image|video)\//.test(hit.contentType ?? "") ? () => previewUrl(hit.fileId) : undefined,
  })), [hits, t]);
  const hitOf = (id: string) => hits.find((hit) => `${hit.fileId}:${hit.messageId}` === id);
  const download = async (id: string) => {
    const hit = hitOf(id);
    if (!hit) return;
    await downloadFile(hit.fileId, hit.name);
  };
  const where = (id: string) => {
    const hit = hitOf(id);
    if (!hit) return null;
    return hit.channelId && hit.teamId ? `/teams?team=${hit.teamId}&channel=${hit.channelId}&post=${hit.conversationId}`
      : `/chat?c=${hit.conversationId}&s=${hit.sequence}&m=${hit.messageId}`;
  };
  /** Where a new version of the file goes (T-122): its channel, or its chat. */
  const versionTarget = (id: string) => {
    const hit = hitOf(id);
    if (!hit) return null;
    return hit.channelId && hit.teamId ? { teamId: hit.teamId, channelId: hit.channelId } : hit.conversationId;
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
    try {
      await withDlpReason((reason) => api.renameFile(hit.fileId, name.trim(), reason), () => askDlpReason(t, [name.trim()]));
      await reload();
    } catch (error) {
      setNotice(error instanceof ApiError && error.code.startsWith("file_dlp") ? error.title : t("files.renameFailed"));
    }
  };
  /** Favorites (T-735): mark or unmark, then every view shows the new state. */
  const toggleFavorite = async (id: string) => {
    const hit = hitOf(id);
    if (!hit) return;
    try { await api.setFileFavorite(hit.fileId, !hit.favorite); await reload(); } catch { setNotice(t("files.favoriteFailed")); }
  };
  const remove = async (id: string) => {
    const hit = hitOf(id);
    if (!hit || !window.confirm(t("files.deleteConfirm", { name: hit.name }))) return;
    await api.deleteFile(hit.fileId);
    setSelectedId(null);
    await reload();
  };
  return <FilesWorkspace files={summaries} selectedId={selectedId} onSelect={(id) => { setSelectedId(id); setPreview(null); setMedia(null); setNotice(null); }} unavailable={files.isError} loading={files.isPending}
    views={<div className="bc-files-views" role="group" aria-label={t("files.views")}>
      {VIEWS.map((item) => <button key={item} type="button" aria-pressed={view === item} onClick={() => { setView(item); setSelectedId(null); setSharer(""); }}>{t(`files.view.${item}`)}</button>)}
      {view === "sharedWithMe" && sharers.length > 1 && <label className="bc-files-sharer">{t("files.sharedBy")}
        <select value={sharer} onChange={(event) => { setSharer(event.target.value); setSelectedId(null); }}>
          <option value="">{t("files.anyone")}</option>
          {sharers.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </select></label>}
    </div>}
    actions={(file) => <>
      <button type="button" onClick={() => void download(file.id)}>{t("files.downloadAction")}</button>
      <button type="button" aria-pressed={hitOf(file.id)?.favorite === true} onClick={() => void toggleFavorite(file.id)}>
        {t(hitOf(file.id)?.favorite ? "files.unfavorite" : "files.favorite")}</button>
      <button type="button" onClick={() => open(file.id)}>{t("files.openWhere")}</button>
      <button type="button" onClick={() => void copyLink(file.id)}>{t("files.copyLink")}</button>
      {TEXT_PREVIEW.test(file.name) && file.sizeBytes <= TEXT_PREVIEW_MAX && <button type="button" onClick={() => void showText(file.id)}>{t("files.preview")}</button>}
      {preview?.id === file.id && besideKind({ name: file.name, contentType: "" }) === "markdown" && <div role="region" aria-label={t("files.previewOf", { name: file.name })}><MarkdownDocument text={preview.text} /></div>}
      {preview?.id === file.id && besideKind({ name: file.name, contentType: "" }) !== "markdown" && <pre className="bc-files-text" aria-label={t("files.previewOf", { name: file.name })}>{preview.text}</pre>}
      {previewable(file.id) && media?.id !== file.id && <button type="button" onClick={() => void showMedia(file.id)}>{t("files.preview")}</button>}
      {media?.id === file.id && <div className="bc-files-media">
        {media.type.startsWith("image/") ? <img src={media.url} alt={file.name} />
          : media.type.startsWith("video/") ? <video src={media.url} controls aria-label={file.name} />
          : media.type.startsWith("audio/") ? <audio src={media.url} controls aria-label={file.name} />
          : <iframe src={media.url} referrerPolicy="no-referrer" title={t("files.pdfPreview", { name: file.name })} />}
        <button type="button" onClick={() => setMedia(null)}>{t("files.hidePreview")}</button>
      </div>}
      {versionTarget(file.id) && <FileVersions fileId={hitOf(file.id)!.fileId} name={file.name} canEdit={view === "sharedByMe"} onChanged={reload}
        target={versionTarget(file.id)!} />}
      {view === "sharedByMe" && <button type="button" onClick={() => void rename(file.id)}>{t("files.rename")}</button>}
      {view === "sharedByMe" && <button type="button" onClick={() => void remove(file.id)}>{t("files.delete")}</button>}
      {notice && <p role="status">{notice}</p>}
    </>} />;
}
