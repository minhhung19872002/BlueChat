import { useTranslation } from "react-i18next";
import { AttachmentList } from "./Attachments";

export interface SharedFileView { fileId: string; name: string; size: number; contentType: string; inline: boolean; author: string; when: string }

/** The Files and Photos tabs of a chat (T-043): every file sent here that the user can read, or only the photos. */
export function FilesPanel({ files, photos, loading }: { files: SharedFileView[]; photos: boolean; loading: boolean }) {
  const { t } = useTranslation();
  return loading ? <p className="bc-chat-status">{t("app.loading")}</p>
    : files.length === 0 ? <p className="bc-chat-status">{t(photos ? "files.nonePhotos" : "files.none")}</p>
    : <ul className="bc-files-list" aria-label={t(photos ? "chat.tab.photos" : "chat.tab.files")}>{files.map((file) => <li key={file.fileId}>
      <AttachmentList attachments={[file]} />
      <span className="bc-attachment-size">{file.author} · {file.when}</span>
    </li>)}</ul>;
}
