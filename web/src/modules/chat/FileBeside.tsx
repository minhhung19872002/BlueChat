import "./ChatDetailsPane.css";
import { CloseOutlined } from "@ant-design/icons";
import { createContext, useContext, useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { markFileOpened } from "../../api/fileOpens";
import { fileBlob } from "../../api/tus";
import { markdownToHtml } from "./markdownHtml";
import { SafeHtml } from "./SafeHtml";

export interface BesideFile { fileId: string; name: string; contentType: string }

export type BesideKind = "pdf" | "html" | "markdown";

/** The kinds a file opens in beside its conversation (T-824; Message Center MC1562279: "PDF, Markdown, or HTML"). */
export function besideKind(file: Pick<BesideFile, "name" | "contentType">): BesideKind | null {
  const name = file.name.toLowerCase();
  if (file.contentType === "application/pdf" || name.endsWith(".pdf")) return "pdf";
  if (file.contentType === "text/html" || name.endsWith(".html") || name.endsWith(".htm")) return "html";
  if (file.contentType === "text/markdown" || name.endsWith(".md") || name.endsWith(".markdown")) return "markdown";
  return null;
}

/** A Markdown file as the document it describes (T-928), or its text as written. Its pictures are links: nothing is loaded from elsewhere. */
export function MarkdownDocument({ text }: { text: string }) {
  const { t } = useTranslation();
  const [source, setSource] = useState(false);
  const html = useMemo(() => markdownToHtml(text.replace(/^\uFEFF?---\r?\n[\s\S]*?\r?\n---\r?\n/, ""), true), [text]);
  return <div className="bc-markdown-file">
    <label><input type="checkbox" checked={source} onChange={(event) => setSource(event.target.checked)} /> {t("files.markdownSource")}</label>
    {source ? <pre className="bc-file-beside-text">{text}</pre> : <SafeHtml className="bc-message-body bc-markdown-document" html={html} />}
  </div>;
}

/** Opens a file from a message beside the conversation; absent where there is no conversation to show (a file list). */
export const FileBesideContext = createContext<((file: BesideFile) => void) | null>(null);
export const useFileBeside = () => useContext(FileBesideContext);

/**
 * A file shown beside the chat it was shared in (T-824; MC1562279: "When users open a PDF, Markdown, or HTML file from a chat or channel
 * message, the conversation appears alongside the file"; "send messages or replies without leaving the file preview"). The conversation
 * keeps its own place and composer; this pane holds only the file. HTML is shown in a sandbox with no scripts, Markdown formatted.
 */
export function FileBesidePane({ file, onClose }: { file: BesideFile; onClose: () => void }) {
  const { t } = useTranslation();
  const kind = besideKind(file);
  const [view, setView] = useState<{ url?: string; text?: string } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    let url: string | undefined;
    setView(null);
    setFailed(false);
    markFileOpened(file.fileId);
    void fileBlob(file.fileId).then(async (blob) => {
      if (!live) return;
      if (kind === "markdown") { const text = await blob.text(); if (live) setView({ text }); return; }
      // The bytes get the type they are shown as, whatever the server sent them as.
      url = URL.createObjectURL(kind === "html" ? new Blob([await blob.text()], { type: "text/html" }) : new Blob([blob], { type: "application/pdf" }));
      if (live) setView({ url }); else URL.revokeObjectURL(url);
    }, () => { if (live) setFailed(true); });
    return () => { live = false; if (url) URL.revokeObjectURL(url); };
  }, [file.fileId, kind]);
  return <aside className="bc-file-beside" aria-label={t("files.beside.pane", { name: file.name })}>
    <header className="bc-file-beside-head">
      <strong>{file.name}</strong>
      <button type="button" className="bc-chat-more" aria-label={t("files.beside.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button>
    </header>
    {failed ? <p role="alert">{t("files.loadFailed")}</p>
      : !view ? <p role="status">{t("files.beside.loading")}</p>
      : view.text !== undefined ? <MarkdownDocument text={view.text} />
      : <iframe className="bc-file-beside-frame" src={view.url} title={t("files.beside.frame", { name: file.name })} referrerPolicy="no-referrer"
          {...(kind === "html" ? { sandbox: "" } : {})} />}
  </aside>;
}
