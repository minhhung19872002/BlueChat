import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { FileHit } from "../../api/types";
import "../calendar/CalendarWorkspace.css";

/** A file already in BlueChat, chosen to attach (T-335). */
export interface CloudFile { fileId: string; name: string; size: number }

/**
 * "Attach files" from the cloud (T-335; Microsoft Support "What's new in Microsoft Teams", August-September 2026: "Select Attach files in a
 * Teams compose box to quickly browse and share cloud-based files"): the files I can read in BlueChat, newest first, with a filter.
 */
export function CloudFilePicker({ load, max, onPick, onClose }: { load: () => Promise<FileHit[]>; max: number; onPick: (files: CloudFile[]) => void;
  onClose: () => void }) {
  const { t } = useTranslation();
  const [hits, setHits] = useState<FileHit[] | null>(null);
  useEffect(() => {
    let live = true;
    void load().then((found) => { if (live) setHits(found); }).catch(() => { if (live) setHits([]); });
    return () => { live = false; };
  }, [load]);
  const [filter, setFilter] = useState("");
  const [chosen, setChosen] = useState<CloudFile[]>([]);
  const needle = filter.trim().toLocaleLowerCase();
  // One line per file, however many messages carried it.
  // A file I opened lately is listed there only (T-708), however many messages carried it.
  const unique = (list: FileHit[]) => [...new Map(list.map((hit) => [hit.fileId, hit])).values()];
  const matches = (hit: FileHit) => !needle || hit.name.toLocaleLowerCase().includes(needle);
  const openedIds = new Set((hits ?? []).filter((hit) => hit.recentlyOpened).map((hit) => hit.fileId));
  const opened = unique((hits ?? []).filter((hit) => hit.recentlyOpened)).filter(matches);
  const files = unique((hits ?? []).filter((hit) => !openedIds.has(hit.fileId))).filter(matches);
  const item = (hit: FileHit) => {
    const picked = chosen.some((file) => file.fileId === hit.fileId);
    return <li key={hit.fileId}><label><input type="checkbox" checked={picked} disabled={!picked && chosen.length >= max}
      onChange={(event) => setChosen((current) => event.target.checked
        ? [...current, { fileId: hit.fileId, name: hit.name, size: hit.size }] : current.filter((file) => file.fileId !== hit.fileId))} />
      <span>{hit.name}</span>{hit.place && <small>{hit.place}</small>}</label></li>;
  };
  return (
    <div className="bc-meeting-dialog bc-cloud-files" role="dialog" aria-label={t("composer.cloudFiles")}
      onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
      <h2>{t("composer.cloudFiles")}</h2>
      <input type="search" aria-label={t("composer.cloudFilter")} placeholder={t("composer.cloudFilter")} value={filter} onChange={(event) => setFilter(event.target.value)} />
      {hits === null ? <p role="status">{t("app.loading")}</p>
        : files.length === 0 && opened.length === 0 ? <p>{t("composer.cloudNone")}</p>
        : <>
          {opened.length > 0 && <><h3>{t("composer.cloudRecentlyOpened")}</h3><ul aria-label={t("composer.cloudRecentlyOpened")}>{opened.map(item)}</ul></>}
          {files.length > 0 && <>{opened.length > 0 && <h3>{t("composer.cloudOther")}</h3>}<ul aria-label={t("composer.cloudOther")}>{files.map(item)}</ul></>}
        </>}
      <div className="bc-meeting-dialog-actions">
        <button type="button" className="bc-primary" disabled={chosen.length === 0} onClick={() => onPick(chosen)}>{t("composer.cloudAttach", { count: chosen.length })}</button>
        <button type="button" onClick={onClose}>{t("composer.cloudCancel")}</button>
      </div>
    </div>
  );
}
