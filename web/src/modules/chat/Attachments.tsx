import { DownloadOutlined, FileOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { fileObjectUrl } from "../../api/tus";

interface AttachmentView { fileId: string; name: string; size: number; contentType: string; inline: boolean }

/** Images that are safe to show appear in the message; every file can be downloaded. Bytes are fetched with the
 * user's token and handed to the page as object URLs, released when the message leaves the screen. */
export function AttachmentList({ attachments }: { attachments: AttachmentView[] }) {
  return <ul className="bc-attachments">{attachments.map((attachment) => <li key={attachment.fileId}>
    {attachment.inline && attachment.contentType.startsWith("image/") ? <InlineImage attachment={attachment} /> : <FileChip attachment={attachment} />}
  </li>)}</ul>;
}

function InlineImage({ attachment }: { attachment: AttachmentView }) {
  const { t } = useTranslation();
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    let created: string | null = null;
    fileObjectUrl(attachment.fileId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [attachment.fileId]);
  if (failed) return <FileChip attachment={attachment} />;
  return url ? <img className="bc-attachment-image" src={url} alt={attachment.name} /> : <span className="bc-chat-status">{t("app.loading")}</span>;
}

function FileChip({ attachment }: { attachment: AttachmentView }) {
  const { t, i18n } = useTranslation();
  const [error, setError] = useState(false);
  const size = new Intl.NumberFormat(i18n.language, { style: "unit", unit: attachment.size >= 1_048_576 ? "megabyte" : "kilobyte", maximumFractionDigits: 1 })
    .format(attachment.size >= 1_048_576 ? attachment.size / 1_048_576 : Math.max(0.1, attachment.size / 1024));
  const download = async () => {
    setError(false);
    try {
      const url = await fileObjectUrl(attachment.fileId);
      const link = document.createElement("a");
      link.href = url;
      link.download = attachment.name;
      link.click();
      setTimeout(() => URL.revokeObjectURL(url), 10_000);
    } catch {
      setError(true);
    }
  };
  return <span className="bc-attachment-file">
    <FileOutlined aria-hidden="true" /> <span>{attachment.name}</span> <span className="bc-attachment-size">{size}</span>
    <button type="button" className="bc-chat-action" aria-label={t("files.download", { name: attachment.name })} onClick={() => void download()}><DownloadOutlined aria-hidden="true" /></button>
    {error && <span role="alert" className="bc-composer-error">{t("files.loadFailed")}</span>}
  </span>;
}
