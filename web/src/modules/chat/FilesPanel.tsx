import type { ReactNode } from "react";
import { FileBesideContext } from "./FileBeside";
import { useTranslation } from "react-i18next";
import { AttachmentList } from "./Attachments";

export interface SharedFileView { fileId: string; name: string; size: number; contentType: string; inline: boolean; author: string; when: string }

/** The Files and Photos tabs of a chat (T-043): every file sent here that the user can read, or only the photos. A channel's Files tab
 * has more: choosing files (T-988), and what each of them offers. Among files an image has its name too: the picture alone does not say it (BUG-354). */
export function FilesPanel({ files, photos, loading, actions, picked, onPick }: { files: SharedFileView[]; photos: boolean; loading: boolean;
  /** More for one file (a channel's Files tab: move it to a folder). */
  actions?: (file: SharedFileView) => ReactNode;
  /** Files chosen to move or copy (T-988, a channel's Files tab), and choosing one or taking it back. */
  picked?: ReadonlySet<string>;
  onPick?: (file: SharedFileView) => void }) {
  const { t } = useTranslation();
  // A file list, not a message: no conversation to show beside the file (T-824; MC1562279).
  return <FileBesideContext.Provider value={null}>{loading ? <p className="bc-chat-status">{t("app.loading")}</p>
    : files.length === 0 ? <p className="bc-chat-status">{t(photos ? "files.nonePhotos" : onPick ? "files.noneHere" : "files.none")}</p>
    : <ul className="bc-files-list" aria-label={t(photos ? "chat.tab.photos" : "chat.tab.files")}>{files.map((file) => <li key={file.fileId} className={onPick ? "bc-file-pickable" : undefined}>
      {onPick && <input type="checkbox" className="bc-file-pick" aria-label={t("files.pick", { name: file.name })} checked={picked?.has(file.fileId) ?? false}
        onChange={() => onPick(file)} />}
      <AttachmentList attachments={[file]} />
      <span className="bc-attachment-size">{!photos && file.inline && file.contentType.startsWith("image/") && <><span className="bc-files-list-name">{file.name}</span> · </>}{file.author} · {file.when}</span>
      {actions?.(file)}
    </li>)}</ul>}</FileBesideContext.Provider>;
}
