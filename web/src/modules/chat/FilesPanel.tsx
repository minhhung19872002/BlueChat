import { CloseOutlined } from "@ant-design/icons";
import { useTranslation } from "react-i18next";
import { AttachmentList } from "./Attachments";

export interface SharedFileView { fileId: string; name: string; size: number; contentType: string; inline: boolean; author: string; when: string }

/** The chat's Files tab (T-043): every file sent here that the user can read, or only the photos. */
export function FilesPanel({ files, photosOnly, onPhotosOnly, onClose, loading }: {
  files: SharedFileView[];
  photosOnly: boolean;
  onPhotosOnly: (value: boolean) => void;
  onClose: () => void;
  loading: boolean;
}) {
  const { t } = useTranslation();
  return (
    <section className="bc-people-panel" aria-label={t("files.tab")}>
      <header><h2>{t("files.tab")}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
      <div className="bc-chat-filters" role="group" aria-label={t("files.view")}>
        <button type="button" className="bc-chat-filter" aria-pressed={!photosOnly} onClick={() => onPhotosOnly(false)}>{t("files.all")}</button>
        <button type="button" className="bc-chat-filter" aria-pressed={photosOnly} onClick={() => onPhotosOnly(true)}>{t("files.photos")}</button>
      </div>
      {loading ? <p className="bc-chat-status">{t("app.loading")}</p> : files.length === 0 ? <p className="bc-chat-status">{t("files.none")}</p>
        : <ul className="bc-files-list">{files.map((file) => <li key={file.fileId}>
          <AttachmentList attachments={[file]} />
          <span className="bc-attachment-size">{file.author} · {file.when}</span>
        </li>)}</ul>}
    </section>
  );
}
