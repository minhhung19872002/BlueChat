import { useState, type ReactNode } from "react";
import { FileBesideContext } from "./FileBeside";
import { useTranslation } from "react-i18next";
import { AttachmentList } from "./Attachments";

export interface SharedFileView { fileId: string; name: string; size: number; contentType: string; inline: boolean; author: string; when: string }

/** The Files and Photos tabs of a chat (T-043): every file sent here that the user can read, or only the photos. A channel's Files tab
 * also takes files straight in, without a post (`onUpload`, T-083). */
export function FilesPanel({ files, photos, loading, onUpload, actions, picked, onPick }: { files: SharedFileView[]; photos: boolean; loading: boolean;
  onUpload?: (file: File) => Promise<void>;
  /** More for one file (a channel's Files tab: move it to a folder). */
  actions?: (file: SharedFileView) => ReactNode;
  /** Files chosen to move or copy (T-988, a channel's Files tab), and choosing one or taking it back. */
  picked?: ReadonlySet<string>;
  onPick?: (file: SharedFileView) => void }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const upload = onUpload && <div className="bc-files-upload">
    <label className="bc-chat-action">{t(busy ? "files.uploadBusy" : "files.upload")}
      <input type="file" className="bc-visually-hidden" disabled={busy} onChange={(event) => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = "";
        if (!file) return;
        setBusy(true);
        setFailed(false);
        void onUpload(file).catch(() => setFailed(true)).finally(() => setBusy(false));
      }} /></label>
    {failed && <p className="bc-composer-error" role="alert">{t("files.uploadFailed")}</p>}
  </div>;
  // A file list, not a message: no conversation to show beside the file (T-824; MC1562279).
  return <FileBesideContext.Provider value={null}>{upload}{loading ? <p className="bc-chat-status">{t("app.loading")}</p>
    : files.length === 0 ? <p className="bc-chat-status">{t(photos ? "files.nonePhotos" : "files.none")}</p>
    : <ul className="bc-files-list" aria-label={t(photos ? "chat.tab.photos" : "chat.tab.files")}>{files.map((file) => <li key={file.fileId} className={onPick ? "bc-file-pickable" : undefined}>
      {onPick && <input type="checkbox" className="bc-file-pick" aria-label={t("files.pick", { name: file.name })} checked={picked?.has(file.fileId) ?? false}
        onChange={() => onPick(file)} />}
      <AttachmentList attachments={[file]} />
      <span className="bc-attachment-size">{file.author} · {file.when}</span>
      {actions?.(file)}
    </li>)}</ul>}</FileBesideContext.Provider>;
}
