import { DownloadOutlined, FileOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { fileObjectUrl } from "../../api/tus";

interface AttachmentView { fileId: string; name: string; size: number; contentType: string; inline: boolean }

/** Images that are safe to show appear in the message; every file can be downloaded. Bytes are fetched with the
 * user's token and handed to the page as object URLs, released when the message leaves the screen. */
export function AttachmentList({ attachments }: { attachments: AttachmentView[] }) {
  return <ul className="bc-attachments">{attachments.map((attachment) => <li key={attachment.fileId}>
    {!attachment.inline ? <FileChip attachment={attachment} />
      : attachment.contentType.startsWith("image/") ? <InlineImage attachment={attachment} />
      : attachment.contentType.startsWith("video/") || attachment.contentType.startsWith("audio/") ? <InlineMedia attachment={attachment} />
      : <FileChip attachment={attachment} openable />}
  </li>)}</ul>;
}

/** Video and audio load only when the user asks to play them, so a chat with large clips stays light. */
function InlineMedia({ attachment }: { attachment: AttachmentView }) {
  const { t } = useTranslation();
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => () => { if (url) URL.revokeObjectURL(url); }, [url]);
  if (failed) return <FileChip attachment={attachment} />;
  if (!url) {
    return <span className="bc-attachment-file"><FileOutlined aria-hidden="true" /> <span>{attachment.name}</span>
      <button type="button" className="bc-chat-action" onClick={() => void fileObjectUrl(attachment.fileId).then(setUrl).catch(() => setFailed(true))}>
        {t("files.play", { name: attachment.name })}</button></span>;
  }

  return attachment.contentType.startsWith("video/")
    ? <video className="bc-attachment-image" src={url} controls aria-label={attachment.name} />
    : <audio src={url} controls aria-label={attachment.name} />;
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

/** `openable` files (PDF) open in the browser's own viewer in a new tab; the rest download. */
function FileChip({ attachment, openable = false }: { attachment: AttachmentView; openable?: boolean }) {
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
  const open = async () => {
    setError(false);
    // Opened before the fetch so a popup blocker sees the click; filled once the bytes are here.
    const tab = window.open("", "_blank");
    if (tab) tab.opener = null;
    try {
      const url = await fileObjectUrl(attachment.fileId);
      if (tab) tab.location.href = url; else window.open(url, "_blank");
      setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch {
      tab?.close();
      setError(true);
    }
  };
  return <span className="bc-attachment-file">
    <FileOutlined aria-hidden="true" /> <span>{attachment.name}</span> <span className="bc-attachment-size">{size}</span>
    {openable && <button type="button" className="bc-chat-action" onClick={() => void open()}>{t("files.openFile", { name: attachment.name })}</button>}
    <button type="button" className="bc-chat-action" aria-label={t("files.download", { name: attachment.name })} onClick={() => void download()}><DownloadOutlined aria-hidden="true" /></button>
    {error && <span role="alert" className="bc-composer-error">{t("files.loadFailed")}</span>}
  </span>;
}
