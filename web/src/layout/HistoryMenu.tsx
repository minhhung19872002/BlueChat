import { Modal } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useLocation, useNavigate } from "react-router-dom";
import { railApps } from "./apps";

/**
 * The history menu (T-416; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Open history menu." Ctrl+H):
 * the places opened lately in this window, newest first, each named by its app and the heading it showed; choosing one goes back there.
 */
export interface HistoryEntry {
  path: string;
  label: string;
}

export const HISTORY_SIZE = 20;

/** The list with a newly opened place on top: an entry for the same place moves up rather than appearing twice. */
export function pushHistory(list: HistoryEntry[], entry: HistoryEntry): HistoryEntry[] {
  return [entry, ...list.filter((item) => item.path !== entry.path)].slice(0, HISTORY_SIZE);
}

/** What a place is called: its app, and the heading of the open pane when there is one ("Chat · Sprint team"). */
export function placeLabel(path: string, appName: (key: string) => string, heading: string | null): string {
  const app = railApps.find((a) => path === a.path || path.startsWith(`${a.path}/`) || path.startsWith(`${a.path}?`));
  const name = app ? appName(app.key) : path.split("?")[0]!;
  const title = heading?.trim();
  return title && title !== name ? `${name} · ${title}` : name;
}

export function HistoryMenu() {
  const { t } = useTranslation();
  const location = useLocation();
  const navigate = useNavigate();
  const [entries, setEntries] = useState<HistoryEntry[]>([]);
  const [open, setOpen] = useState(false);
  const here = `${location.pathname}${location.search}`;
  const current = useRef(here);
  current.current = here;

  useEffect(() => {
    const name = (key: string) => t(`nav.${key}`);
    setEntries((list) => pushHistory(list, { path: here, label: placeLabel(here, name, null) }));
    // The pane's heading appears once its data has loaded.
    const later = window.setTimeout(() => {
      if (current.current !== here) return;
      const heading = document.querySelector("#bc-main h2, #bc-main h1")?.textContent ?? null;
      setEntries((list) => list.map((item) => item.path === here ? { ...item, label: placeLabel(here, name, heading) } : item));
    }, 800);
    return () => window.clearTimeout(later);
  }, [here, t]);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.code !== "KeyH" || !(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey) return;
      event.preventDefault(); // never the browser's own history
      setOpen((was) => !was);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  const go = (path: string) => { setOpen(false); navigate(path); };
  // The dialog takes the focus itself when it opens: hand it to the newest place, so Enter goes back there.
  const list = useRef<HTMLUListElement>(null);
  useEffect(() => {
    if (!open) return;
    const later = window.setTimeout(() => list.current?.querySelector<HTMLElement>("button")?.focus(), 50);
    return () => window.clearTimeout(later);
  }, [open]);
  return (
    <Modal open={open} title={t("recentPlaces.title")} footer={null} onCancel={() => setOpen(false)} destroyOnHidden>
      {entries.length <= 1 ? <p>{t("recentPlaces.empty")}</p> : (
        <ul ref={list} className="bc-history" aria-label={t("recentPlaces.title")}>
          {entries.slice(1).map((entry) => (
            <li key={entry.path}><button type="button" onClick={() => go(entry.path)}>{entry.label}</button></li>
          ))}
        </ul>
      )}
    </Modal>
  );
}
