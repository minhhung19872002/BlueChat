import { CloseOutlined, DownloadOutlined, LeftOutlined, RightOutlined } from "@ant-design/icons";
import { createContext, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { fileObjectUrl } from "../../api/tus";
import { downloadFile } from "../../store/downloads";
import { QrNotice } from "./Attachments";
import { useQrScreen } from "./qrScreen";

/** Opens the image viewer at one file; given only where a viewer is shown (a chat's messages). */
export const LightboxContext = createContext<((fileId: string) => void) | null>(null);

export interface LightboxImage { fileId: string; name: string; messageId: string; author: string;
  /** From a guest or someone of another organisation: a QR code stays blurred here too (T-496). */
  screenQr?: boolean }

/**
 * The image viewer (T-317; Microsoft Support "What's new in Microsoft Teams", March 2026, read 2026-12-13: the Lightbox lets you scroll
 * through the images in a chat, and "Show message" goes to the message an image came with). Previous/next walk the chat's images in
 * order (arrow keys too), Escape closes, the image can be downloaded.
 */
export function ImageLightbox({ images, startId, onClose, onShowMessage }: {
  images: LightboxImage[]; startId: string; onClose: () => void; onShowMessage: (messageId: string) => void;
}) {
  const { t } = useTranslation();
  const [index, setIndex] = useState(() => Math.max(0, images.findIndex((image) => image.fileId === startId)));
  const image = images[Math.min(index, images.length - 1)];
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (!image) return;
    let live = true;
    let created: string | null = null;
    setUrl(null);
    setFailed(false);
    fileObjectUrl(image.fileId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [image?.fileId]);
  const qr = useQrScreen(image?.fileId ?? "", url, image?.screenQr === true);
  const go = (step: number) => setIndex((current) => Math.min(images.length - 1, Math.max(0, current + step)));
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose();
      else if (event.key === "ArrowLeft") go(-1);
      else if (event.key === "ArrowRight") go(1);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });
  if (!image) return null;
  const download = () => void downloadFile(image.fileId, image.name).catch(() => undefined);
  return <div className="bc-lightbox" role="dialog" aria-modal="true" aria-label={t("files.viewer", { name: image.name })}>
    <header className="bc-lightbox-bar">
      <span className="bc-lightbox-title"><strong>{image.name}</strong> <span>{image.author}</span>
        <span>{t("files.viewerPosition", { index: index + 1, count: images.length })}</span></span>
      <button type="button" className="bc-chat-action" onClick={() => { onShowMessage(image.messageId); onClose(); }}>{t("files.showMessage")}</button>
      <button type="button" className="bc-chat-more" aria-label={t("files.download", { name: image.name })} disabled={!url} onClick={download}><DownloadOutlined aria-hidden="true" /></button>
      <button type="button" className="bc-chat-more" aria-label={t("files.viewerClose")} autoFocus onClick={onClose}><CloseOutlined aria-hidden="true" /></button>
    </header>
    <div className="bc-lightbox-stage">
      <button type="button" className="bc-lightbox-step" aria-label={t("files.viewerPrevious")} disabled={index === 0} onClick={() => go(-1)}><LeftOutlined aria-hidden="true" /></button>
      {url && qr.hidden ? <QrNotice name={image.name} url={url} found={qr.found} onReveal={qr.reveal} /> : url ? <img src={url} alt={image.name} /> : failed ? <p role="alert">{t("files.loadFailed")}</p> : <p>{t("app.loading")}</p>}
      <button type="button" className="bc-lightbox-step" aria-label={t("files.viewerNext")} disabled={index === images.length - 1} onClick={() => go(1)}><RightOutlined aria-hidden="true" /></button>
    </div>
  </div>;
}
