import { CheckCircleOutlined, CloseOutlined, DownloadOutlined, ExclamationCircleOutlined, LoadingOutlined } from "@ant-design/icons";
import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../format";
import { downloadFile, keepDownloadsFor, useDownloads } from "../store/downloads";
import { useSession } from "../store/session";

/** Opens and closes the download manager: Ctrl+Alt+D (T-323). */
export const DOWNLOADS_SHORTCUT = "Ctrl+Alt+D";

/**
 * The download manager in the top bar (T-323): the files the person downloaded on this device, newest first, with their state; a failed one can
 * be tried again, any can be downloaded again or taken off the list. Opens with the button or Ctrl+Alt+D; Escape closes it.
 */
export function DownloadsButton() {
  const { t, i18n } = useTranslation();
  const { entries, open, setOpen, remove, clear } = useDownloads();
  const userId = useSession((state) => state.me?.userId ?? null);
  useEffect(() => keepDownloadsFor(userId), [userId]);
  const button = useRef<HTMLButtonElement>(null);
  const going = entries.filter((entry) => entry.state === "downloading").length;
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.altKey && !event.shiftKey && event.key.toLowerCase() === "d") {
        event.preventDefault();
        setOpen(!useDownloads.getState().open);
      } else if (event.key === "Escape" && useDownloads.getState().open) {
        setOpen(false);
        button.current?.focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [setOpen]);
  const time = (at: number) => dateFormat(i18n.language, { timeStyle: "short" }).format(new Date(at));
  return <div className="bc-downloads">
    <button ref={button} type="button" className="bc-downloads-button" aria-label={t("downloads.title")} title={`${t("downloads.title")} (${DOWNLOADS_SHORTCUT})`}
      aria-keyshortcuts="Control+Alt+D" aria-expanded={open} onClick={() => setOpen(!open)}>
      {going > 0 ? <LoadingOutlined aria-hidden="true" /> : <DownloadOutlined aria-hidden="true" />}
    </button>
    {open && <section className="bc-downloads-panel" role="dialog" aria-label={t("downloads.title")}>
      <header><h2>{t("downloads.title")}</h2>
        {entries.some((entry) => entry.state !== "downloading") && <button type="button" className="bc-chat-action" onClick={clear}>{t("downloads.clear")}</button>}
        <button type="button" className="bc-chat-more" aria-label={t("downloads.close")} onClick={() => setOpen(false)}><CloseOutlined aria-hidden="true" /></button>
      </header>
      {entries.length === 0 ? <p className="bc-downloads-empty">{t("downloads.empty")}</p>
        : <ul>{entries.map((entry) => <li key={entry.id}>
          {entry.state === "downloading" ? <LoadingOutlined aria-hidden="true" /> : entry.state === "done" ? <CheckCircleOutlined aria-hidden="true" /> : <ExclamationCircleOutlined aria-hidden="true" />}
          <span className="bc-downloads-copy"><strong>{entry.name}</strong>
            <span>{t(`downloads.state.${entry.state}`)} · {time(entry.startedAt)}</span></span>
          {entry.state !== "downloading" && <button type="button" className="bc-chat-action" onClick={() => { remove(entry.id); void downloadFile(entry.fileId, entry.name).catch(() => undefined); }}>
            {t(entry.state === "failed" ? "downloads.retry" : "downloads.again")}</button>}
          {entry.state !== "downloading" && <button type="button" className="bc-chat-more" aria-label={t("downloads.remove", { name: entry.name })} onClick={() => remove(entry.id)}><CloseOutlined aria-hidden="true" /></button>}
        </li>)}</ul>}
    </section>}
  </div>;
}
