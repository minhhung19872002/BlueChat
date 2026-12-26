import { AppstoreOutlined, ArrowLeftOutlined, FileOutlined, SearchOutlined, UnorderedListOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { useSession } from "../../store/session";
import "./FilesWorkspace.css";

export interface FileSummary {
  id: string; name: string; sizeBytes: number; updatedAt: string; location: string;
  /** An image to show in the grid in place of the icon (T-320): loads it and returns an object URL, released when the tile goes. */
  thumbnail?: () => Promise<string>;
}


/** The grid tile's picture: the image once the tile is on screen, else the file icon (also when loading fails). */
export function Thumbnail({ load }: { load: () => Promise<string> }) {
  const [url, setUrl] = useState<string | null>(null);
  const [visible, setVisible] = useState(() => typeof IntersectionObserver === "undefined");
  const ref = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (visible || !ref.current) return;
    const observer = new IntersectionObserver((entries) => { if (entries.some((entry) => entry.isIntersecting)) setVisible(true); });
    observer.observe(ref.current);
    return () => observer.disconnect();
  }, [visible]);
  useEffect(() => {
    if (!visible) return;
    let live = true;
    let made: string | null = null;
    load().then((value) => { made = value; if (live) setUrl(value); else URL.revokeObjectURL(value); }).catch(() => undefined);
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [visible, load]);
  return <span ref={ref} className={`bc-files-icon${url ? " has-thumbnail" : ""}`}>{url ? <img src={url} alt="" /> : <FileOutlined aria-hidden="true" />}</span>;
}

interface FilesWorkspaceProps {
  files: FileSummary[];
  selectedId: string | null;
  onSelect?: (id: string) => void;
  unavailable?: boolean;
  /** Still asking the server: an empty list then does not mean there are no files. */
  loading?: boolean;
  /** Above the list: which files to show (recent, mine, in teams). */
  views?: ReactNode;
  /** What can be done with the selected file (download, open where it was sent). */
  actions?: (file: FileSummary) => ReactNode;
}

/** Kinds of file to narrow the list to (T-363), by the name's ending. */
export const FILE_KINDS = {
  documents: ["doc", "docx", "odt", "rtf", "txt", "md"],
  spreadsheets: ["xls", "xlsx", "ods", "csv"],
  presentations: ["ppt", "pptx", "odp"],
  pdf: ["pdf"],
  images: ["png", "jpg", "jpeg", "gif", "webp", "bmp", "svg", "heic", "avif"],
  videos: ["mp4", "mov", "webm", "mkv", "avi"],
} as const;
export type FileKind = keyof typeof FILE_KINDS;

export function fileKindOf(name: string): FileKind | null {
  const dot = name.lastIndexOf(".");
  const ending = dot >= 0 ? name.slice(dot + 1).toLowerCase() : "";
  return (Object.keys(FILE_KINDS) as FileKind[]).find((kind) => (FILE_KINDS[kind] as readonly string[]).includes(ending)) ?? null;
}

/** Receives authorized file metadata from the caller; this view does not fetch or invent files. */
export function FilesWorkspace({ files, selectedId, onSelect, unavailable = false, loading = false, views, actions }: FilesWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const timeZone = useSession((state) => state.settings.timeZone);
  const hourCycle = useSession((state) => state.settings.hourCycle);
  const [filter, setFilter] = useState("");
  const [sort, setSort] = useState<"recent" | "name">("recent");
  const [kind, setKind] = useState<FileKind | "all">("all");
  // List or grid (T-320; Microsoft Support "What's new in Microsoft Teams", February 2026, read 2026-12-13: file results can switch to
  // "Grid view"); the choice is kept on this device.
  const [layout, setLayoutState] = useState<"list" | "grid">(() => (localStorage.getItem("bc.files.layout") === "grid" ? "grid" : "list"));
  const setLayout = (value: "list" | "grid") => { setLayoutState(value); localStorage.setItem("bc.files.layout", value); };
  const [mobileDetail, setMobileDetail] = useState(Boolean(selectedId));
  const selected = files.find((file) => file.id === selectedId);
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const visible = files.filter((file) => file.name.toLocaleLowerCase(i18n.language).includes(query)
    && (kind === "all" || fileKindOf(file.name) === kind)).slice().sort((a, b) =>
    sort === "name" ? a.name.localeCompare(b.name, i18n.language) : (Date.parse(b.updatedAt) || 0) - (Date.parse(a.updatedAt) || 0));
  useEffect(() => { if (selectedId) setMobileDetail(true); }, [selectedId]);

  function dateLabel(value: string): string {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? t("files.unknown") : dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone: timeZone ?? undefined, hourCycle: hourCycle ?? undefined }).format(date);
  }
  function sizeLabel(bytes: number): string {
    if (!Number.isFinite(bytes) || bytes < 0) return t("files.unknown");
    const unit = bytes < 1024 ? "bytes" : bytes < 1024 ** 2 ? "kib" : bytes < 1024 ** 3 ? "mib" : "gib";
    const scale = unit === "bytes" ? 1 : unit === "kib" ? 1024 : unit === "mib" ? 1024 ** 2 : 1024 ** 3;
    return t(`files.units.${unit}`, { amount: new Intl.NumberFormat(i18n.language, { maximumFractionDigits: 1 }).format(bytes / scale) });
  }

  return (
    <div className={`bc-files ${mobileDetail && selected ? "bc-files-detail-open" : ""}`}>
      <section className="bc-files-pane" aria-label={t("files.listLabel")}>
        <span className="bc-files-kicker">{t("files.workspace")}</span><h1>{t("nav.files")}</h1>
        {unavailable ? <p className="bc-files-status">{t("files.unavailable")}</p> : <>
          <div className="bc-files-toolbar"><label className="bc-files-search"><SearchOutlined aria-hidden="true" /><span className="bc-files-sr">{t("files.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("files.search")} /></label><label><span className="bc-files-sr">{t("files.kind")}</span><select value={kind} onChange={(event) => setKind(event.target.value as typeof kind)}><option value="all">{t("files.kindAll")}</option>{(Object.keys(FILE_KINDS) as FileKind[]).map((item) => <option key={item} value={item}>{t(`files.kind_${item}`)}</option>)}</select></label><label><span className="bc-files-sr">{t("files.sort")}</span><select value={sort} onChange={(event) => setSort(event.target.value as typeof sort)}><option value="recent">{t("files.sortRecent")}</option><option value="name">{t("files.sortName")}</option></select></label>
            <div className="bc-files-layout" role="radiogroup" aria-label={t("files.layout")}>
              <button type="button" role="radio" aria-checked={layout === "list"} aria-label={t("files.layoutList")} onClick={() => setLayout("list")}><UnorderedListOutlined aria-hidden="true" /></button>
              <button type="button" role="radio" aria-checked={layout === "grid"} aria-label={t("files.layoutGrid")} onClick={() => setLayout("grid")}><AppstoreOutlined aria-hidden="true" /></button>
            </div></div>
          {views}{visible.length === 0 ? <p className="bc-files-status" role={loading ? "status" : undefined}>{loading ? t("app.loading") : query || kind !== "all" ? t("files.noResults") : t("empty.files.title")}</p> : <ul className={`bc-files-items${layout === "grid" ? " is-grid" : ""}`}>{visible.map((file) => <li key={file.id}><button type="button" className={selectedId === file.id ? "is-selected" : ""} aria-current={selectedId === file.id ? "true" : undefined} onClick={() => { onSelect?.(file.id); setMobileDetail(true); }}>{layout === "grid" && file.thumbnail ? <Thumbnail load={file.thumbnail} /> : <span className="bc-files-icon"><FileOutlined aria-hidden="true" /></span>}<span className="bc-files-copy"><strong>{file.name}</strong><span>{file.location}</span></span><span className="bc-files-meta">{sizeLabel(file.sizeBytes)}<br />{dateLabel(file.updatedAt)}</span></button></li>)}</ul>}
        </>}
      </section>
      <aside className="bc-files-detail" aria-label={selected?.name ?? t("files.details")}>
        {selected ? <>
          <header className="bc-files-detail-header"><button className="bc-files-back" type="button" aria-label={t("files.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button><h2>{t("files.details")}</h2></header>
          <div className="bc-files-card"><span className="bc-files-large-icon"><FileOutlined aria-hidden="true" /></span><h3>{selected.name}</h3><dl><div><dt>{t("files.location")}</dt><dd>{selected.location}</dd></div><div><dt>{t("files.size")}</dt><dd>{sizeLabel(selected.sizeBytes)}</dd></div><div><dt>{t("files.updated")}</dt><dd>{dateLabel(selected.updatedAt)}</dd></div></dl>{actions && <div className="bc-files-actions">{actions(selected)}</div>}</div>
        </> : <div className="bc-files-empty"><span className="bc-files-large-icon"><FileOutlined aria-hidden="true" /></span><h2>{unavailable ? t("files.unavailableTitle") : t("files.selectTitle")}</h2><p>{unavailable ? t("files.unavailable") : t("files.selectBody")}</p></div>}
      </aside>
    </div>
  );
}
