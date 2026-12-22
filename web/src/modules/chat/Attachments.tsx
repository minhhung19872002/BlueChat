import { CopyOutlined, DownloadOutlined, FileOutlined, FontSizeOutlined, LinkOutlined, PlayCircleOutlined, ReadOutlined, ShareAltOutlined } from "@ant-design/icons";
import { createContext, useContext, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { markFileOpened } from "../../api/fileOpens";
import { besideKind, useFileBeside } from "./FileBeside";
import { messageImageUrl, previewUrl } from "../../api/filePreview";
import { fileBlob, fileObjectUrl } from "../../api/tus";
import { AltTextForm } from "./AltTextForm";
import { LightboxContext } from "./Lightbox";
import { downloadFile } from "../../store/downloads";
import { useQrScreen } from "./qrScreen";

/** Sharing one image to another chat or channel (T-542): opens the picker for that image. */
export const ImageShareContext = createContext<((image: { fileId: string; name: string }) => void) | null>(null);

interface AttachmentView { fileId: string; name: string; size: number; contentType: string; inline: boolean; altText?: string | null }


/** Images that are safe to show appear in the message; every file can be downloaded. Bytes are fetched with the
 * user's token and handed to the page as object URLs, released when the message leaves the screen. */
export function AttachmentList({ attachments, onCopyLink, screenQr = false, editAltText = false }: { attachments: AttachmentView[];
  /** My own message (T-707): its images' alt text can be changed after sending. */
  editAltText?: boolean;
  /** A link to the message the files came with (T-491: "copy links" from an image). */
  onCopyLink?: () => Promise<unknown>;
  /** Sent by a guest or someone of another organisation: images with a QR code stay blurred until shown (T-496). */
  screenQr?: boolean }) {
  return <ul className="bc-attachments">{attachments.map((attachment) => <li key={attachment.fileId}>
    {!attachment.inline ? <FileChip attachment={attachment} />
      : attachment.contentType.startsWith("image/") ? <InlineImage attachment={attachment} onCopyLink={onCopyLink} screenQr={screenQr} editAltText={editAltText} />
      : attachment.contentType.startsWith("video/") || attachment.contentType.startsWith("audio/") ? <InlineMedia attachment={attachment} />
      : attachment.contentType === "application/pdf" ? <InlinePdf attachment={attachment} />
      : <FileChip attachment={attachment} openable />}
  </li>)}</ul>;
}

/** Bytes fetched only when asked, as an object URL released when replaced or when the component goes away, also when
 * the fetch finishes after that (switching chat right after clicking). */
function useOnDemandUrl(fileId: string) {
  const [url, setUrlState] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const live = useRef(true);
  useEffect(() => { live.current = true; return () => { live.current = false; }; }, []);
  useEffect(() => () => { if (url) URL.revokeObjectURL(url); }, [url]);
  const setUrl = (value: string | null) => setUrlState(value);
  const load = () => {
    void fileObjectUrl(fileId).then((objectUrl) => {
      if (live.current) setUrlState(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => { if (live.current) setFailed(true); });
  };
  return { url, setUrl, failed, setFailed, load };
}

/** A PDF shows in the browser's own viewer inside the message when asked (loaded only then); it can still be opened in a
 * tab or downloaded. */
function InlinePdf({ attachment }: { attachment: AttachmentView }) {
  const { t } = useTranslation();
  const { url, setUrl, failed, setFailed, load } = useOnDemandUrl(attachment.fileId);
  return <div className="bc-attachment-pdf">
    <FileChip attachment={attachment} openable />
    {url ? <>
      <iframe className="bc-attachment-pdf-frame" src={url} referrerPolicy="no-referrer" title={t("files.pdfPreview", { name: attachment.name })} />
      <button type="button" className="bc-chat-action" onClick={() => setUrl(null)}>{t("files.hidePreview")}</button>
    </> : <button type="button" className="bc-chat-action" onClick={() => { setFailed(false); load(); }}>
      {t("files.showPreview", { name: attachment.name })}</button>}
    {failed && <span role="alert" className="bc-composer-error">{t("files.loadFailed")}</span>}
  </div>;
}

/** Video and audio load only when the user asks to play them, so a chat with large clips stays light. */
function InlineMedia({ attachment }: { attachment: AttachmentView }) {
  const { t } = useTranslation();
  const { url, failed, load } = useOnDemandUrl(attachment.fileId);
  const isVideo = attachment.contentType.startsWith("video/");
  // A frame of the video, where its sender's app kept one (T-924).
  const [poster, setPoster] = useState<string | null>(null);
  useEffect(() => {
    if (!isVideo) return;
    let live = true;
    let made: string | null = null;
    previewUrl(attachment.fileId).then((value) => { made = value; if (live) setPoster(value); else URL.revokeObjectURL(value); }).catch(() => undefined);
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [attachment.fileId, isVideo]);
  if (failed) return <FileChip attachment={attachment} />;
  if (!url && poster) {
    return <span className="bc-attachment-poster">
      <button type="button" className="bc-attachment-open" aria-label={t("files.play", { name: attachment.name })} onClick={() => { markFileOpened(attachment.fileId); load(); }}>
        <img className="bc-attachment-image" src={poster} alt="" /><PlayCircleOutlined aria-hidden="true" /></button>
      <small>{attachment.name}</small></span>;
  }

  if (!url) {
    return <span className="bc-attachment-file"><FileOutlined aria-hidden="true" /> <span>{attachment.name}</span>
      <button type="button" className="bc-chat-action" onClick={() => { markFileOpened(attachment.fileId); load(); }}>
        {t("files.play", { name: attachment.name })}</button></span>;
  }

  return isVideo
    ? <video className="bc-attachment-image" src={url} controls autoPlay={poster !== null} aria-label={attachment.name} />
    : <audio src={url} controls aria-label={attachment.name} />;
}

/** An image as PNG on the clipboard (the only image type browsers write); others are redrawn as PNG first. The whole image, not its preview. */
export async function copyImageToClipboard(fileId: string): Promise<void> {
  const blob = await fileBlob(fileId);
  const png = blob.type === "image/png" ? blob : await new Promise<Blob>((resolve, reject) => {
    const image = new Image();
    const url = URL.createObjectURL(blob);
    image.onload = () => {
      URL.revokeObjectURL(url);
      const canvas = document.createElement("canvas");
      canvas.width = image.naturalWidth;
      canvas.height = image.naturalHeight;
      canvas.getContext("2d")?.drawImage(image, 0, 0);
      canvas.toBlob((made) => made ? resolve(made) : reject(new Error("no_png")), "image/png");
    };
    image.onerror = () => { URL.revokeObjectURL(url); reject(new Error("no_image")); };
    image.src = url;
  });
  await navigator.clipboard.write([new ClipboardItem({ "image/png": png })]);
}

/**
 * Quick share for an image (T-491). Microsoft Support "What's new in Microsoft Teams" (June 2026, read 2026-12-14): "Image sharing
 * options are available from hover, right-click, overflow menus". Here: copy the image, copy a link to its message, download it, from a
 * bar shown on hover or focus and from the image's own menu on right-click (or Shift+F10).
 */
function ImageShare({ attachment, onCopyLink, menu, onCloseMenu, onDescribe }: { attachment: AttachmentView;
  onCopyLink?: () => Promise<unknown>; menu: boolean; onCloseMenu: () => void;
  /** "More actions > Edit alt text" after sending (T-707), on my own image. */
  onDescribe?: () => void }) {
  const { t } = useTranslation();
  const [state, setState] = useState<string | null>(null);
  const shareTo = useContext(ImageShareContext);
  useEffect(() => {
    if (!state) return;
    const timer = window.setTimeout(() => setState(null), 2500);
    return () => window.clearTimeout(timer);
  }, [state]);
  const run = (action: () => Promise<unknown>, done: string) => { onCloseMenu(); void action().then(() => setState(done), () => setState("files.shareFailed")); };
  const items = [
    typeof ClipboardItem !== "undefined" && typeof navigator.clipboard?.write === "function"
      ? { key: "copy", label: t("files.copyImage"), icon: <CopyOutlined aria-hidden="true" />, act: () => run(() => copyImageToClipboard(attachment.fileId), "files.imageCopied") } : null,
    shareTo ? { key: "share", label: t("files.shareImageTo"), icon: <ShareAltOutlined aria-hidden="true" />,
      act: () => { onCloseMenu(); shareTo({ fileId: attachment.fileId, name: attachment.name }); } } : null,
    onCopyLink ? { key: "link", label: t("chat.copyLink"), icon: <LinkOutlined aria-hidden="true" />, act: () => run(onCopyLink, "chat.linkCopied") } : null,
    { key: "download", label: t("files.download", { name: attachment.name }), icon: <DownloadOutlined aria-hidden="true" />,
      act: () => run(() => downloadFile(attachment.fileId, attachment.name), "files.downloadStarted") },
    onDescribe ? { key: "alt", label: t(attachment.altText ? "files.editAltTextOf" : "files.addAltTextOf", { name: attachment.name }), icon: <FontSizeOutlined aria-hidden="true" />,
      act: () => { onCloseMenu(); onDescribe(); } } : null,
  ].filter((item): item is NonNullable<typeof item> => item !== null);
  return <>
    <span className="bc-image-actions" role="group" aria-label={t("files.imageActions", { name: attachment.name })}>
      {items.map((item) => <button key={item.key} type="button" className="bc-chat-action" aria-label={item.label} title={item.label} onClick={item.act}>{item.icon}</button>)}
    </span>
    {menu && <div className="bc-image-menu" role="menu" aria-label={t("files.imageActions", { name: attachment.name })}
      onKeyDown={(event) => { if (event.key === "Escape") onCloseMenu(); }}>
      {items.map((item, index) => <button key={item.key} type="button" role="menuitem" autoFocus={index === 0} onClick={item.act}>{item.label}</button>)}
    </div>}
    {state && <span role="status" className="bc-chat-action-status">{t(state)}</span>}
  </>;
}

/** A QR code image from outside the organisation behind a blur, with why and "Show image" (T-496). */
export function QrNotice({ name, url, found, onReveal }: { name: string; url: string; found: boolean; onReveal: () => void }) {
  const { t } = useTranslation();
  return <span className="bc-qr-screen">
    <img className="bc-qr-blurred" src={url} alt="" aria-hidden="true" />
    {found && <span className="bc-qr-notice" role="note">
      <span>{t("files.qrHidden")}</span>
      <button type="button" onClick={onReveal} aria-label={t("files.qrShowNamed", { name })}>{t("files.qrShow")}</button>
    </span>}
  </span>;
}

function InlineImage({ attachment, onCopyLink, screenQr, editAltText = false }: { attachment: AttachmentView; onCopyLink?: () => Promise<unknown>; screenQr: boolean;
  editAltText?: boolean }) {
  const { t } = useTranslation();
  const [describing, setDescribing] = useState(false);
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const [menu, setMenu] = useState(false);
  useEffect(() => {
    let live = true;
    let created: string | null = null;
    // An image screened for QR codes (T-496) is read whole: its preview comes from the sender and might not show the code.
    (screenQr ? fileObjectUrl(attachment.fileId) : messageImageUrl(attachment.fileId)).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [attachment.fileId, screenQr]);
  const view = useContext(LightboxContext);
  const qr = useQrScreen(attachment.fileId, url, screenQr);
  if (failed) return <FileChip attachment={attachment} />;
  if (!url) return <span className="bc-chat-status">{t("app.loading")}</span>;
  if (qr.hidden) return <QrNotice name={attachment.name} url={url} found={qr.found} onReveal={qr.reveal} />;
  // Its alt text when the sender gave one (T-707), else its name.
  const image = <img className="bc-attachment-image" src={url} alt={attachment.altText || attachment.name} />;
  return <span className="bc-image-share" onContextMenu={(event) => { event.preventDefault(); setMenu(true); }}
    onKeyDown={(event) => { if (event.shiftKey && event.key === "F10") { event.preventDefault(); setMenu(true); } }}
    onBlur={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setMenu(false); }}>
    {view ? <button type="button" className="bc-attachment-open" aria-label={t("files.viewImage", { name: attachment.name })} onClick={() => { markFileOpened(attachment.fileId); view(attachment.fileId); }}>{image}</button> : image}
    <ImageShare attachment={attachment} onCopyLink={onCopyLink} menu={menu} onCloseMenu={() => setMenu(false)}
      onDescribe={editAltText ? () => setDescribing(true) : undefined} />
    {describing && <AltTextForm name={attachment.name} initial={attachment.altText ?? ""} onCancel={() => setDescribing(false)}
      onSave={async (text) => (await import("../../api/client")).api.setFileAltText(attachment.fileId, text)} />}
  </span>;
}

/** `openable` files (PDF) open in the browser's own viewer in a new tab; the rest download. */
function FileChip({ attachment, openable = false }: { attachment: AttachmentView; openable?: boolean }) {
  const { t, i18n } = useTranslation();
  // Beside the conversation (T-824), where the message is shown in one.
  const beside = useFileBeside();
  const [error, setError] = useState(false);
  const size = new Intl.NumberFormat(i18n.language, { style: "unit", unit: attachment.size >= 1_048_576 ? "megabyte" : "kilobyte", maximumFractionDigits: 1 })
    .format(attachment.size >= 1_048_576 ? attachment.size / 1_048_576 : Math.max(0.1, attachment.size / 1024));
  const download = async () => {
    setError(false);
    try {
      await downloadFile(attachment.fileId, attachment.name);
    } catch {
      setError(true);
    }
  };
  const open = async () => {
    setError(false);
    // Opened before the fetch so a popup blocker sees the click; filled once the bytes are here.
    const tab = window.open("", "_blank");
    if (tab) tab.opener = null;
    markFileOpened(attachment.fileId);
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
    {beside && besideKind(attachment) && <button type="button" className="bc-chat-action" title={t("files.beside.open", { name: attachment.name })}
      aria-label={t("files.beside.open", { name: attachment.name })} onClick={() => beside(attachment)}><ReadOutlined aria-hidden="true" /></button>}
    <button type="button" className="bc-chat-action" aria-label={t("files.download", { name: attachment.name })} onClick={() => void download()}><DownloadOutlined aria-hidden="true" /></button>
    {error && <span role="alert" className="bc-composer-error">{t("files.loadFailed")}</span>}
  </span>;
}
