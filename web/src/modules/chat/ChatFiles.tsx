import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { downloadZip } from "../../store/downloads";
import "../teams/FileTransfer.css";
import { FilesPanel, type SharedFileView } from "./FilesPanel";

/** One download holds this many files (FileTransferRules.MaxItems). */
const MAX_FILES = 100;

/** The Files and Photos tabs of a chat, where several files are chosen and downloaded as one ZIP (T-1004), as in a channel's Files tab. */
export function ChatFiles({ chatName, files, photos, loading }: { chatName: string; files: SharedFileView[]; photos: boolean; loading: boolean }) {
  const { t } = useTranslation();
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const [download, setDownload] = useState<"none" | "running" | { failed: string }>("none");
  // One file may have been sent more than once: it is one file. What is no longer listed is no longer chosen.
  const ids = [...new Set(files.map((file) => file.fileId))];
  const chosen = ids.filter((id) => picked.has(id));
  const all = ids.length > 0 && chosen.length === ids.length;
  const toggle = ({ fileId }: SharedFileView) => {
    const next = new Set(chosen);
    if (!next.delete(fileId)) next.add(fileId);
    setPicked(next);
  };
  const save = () => {
    setDownload("running");
    void downloadZip({ teamId: null, channelId: null, fileIds: chosen, folderIds: [] }, `${chatName || t("chat.tab.files")}.zip`).then(() => setDownload("none"),
      (error: unknown) => setDownload({ failed: error instanceof ApiError ? error.message : t("files.downloadFailed") }));
  };
  return <>
    {!loading && ids.length > 1 && <div className="bc-file-pickbar" role="group" aria-label={t("files.pickBar")}>
      <label><input type="checkbox" className="bc-file-pick" checked={all} ref={(box) => { if (box) box.indeterminate = chosen.length > 0 && !all; }}
        onChange={() => setPicked(all ? new Set() : new Set(ids))} /> {t("files.pickAll")}</label>
      {chosen.length > 0 && <>
        <span role="status">{t("files.picked", { count: chosen.length })}</span>
        <button type="button" className="bc-chat-action" disabled={download === "running" || chosen.length > MAX_FILES} onClick={save}>{t("files.downloadSelected")}</button>
        <button type="button" className="bc-chat-action" onClick={() => setPicked(new Set())}>{t("files.pickClear")}</button>
        {chosen.length > MAX_FILES && <span role="alert">{t("files.pickAtMost", { count: MAX_FILES })}</span>}
      </>}
      {download === "running" && <span role="status">{t("files.downloading")}</span>}
      {typeof download === "object" && <span role="alert">{download.failed}</span>}
    </div>}
    <FilesPanel photos={photos} loading={loading} files={files} {...(ids.length > 1 ? { picked: new Set(chosen), onPick: toggle } : {})} />
  </>;
}
