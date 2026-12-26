import { ArrowLeftOutlined, BellOutlined, CalendarOutlined, CommentOutlined, PhoneOutlined, SmileOutlined, TagOutlined } from "@ant-design/icons";
import { dateTimeFormat } from "../../dateFormats";
import { initials, toneOf } from "../../initials";
import { PersonPhoto } from "../../presence/PersonPhoto";
import { PersonName } from "../../presence/PersonCard";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { FirstUse } from "../../layout/FirstUse";
import { useNarrow } from "../../layout/useNarrow";
import { useSession } from "../../store/session";
import "./ActivityWorkspace.css";

export type ActivityKind = "mention" | "tagMention" | "reply" | "reaction" | "call" | "meeting" | "other";
export interface ActivityItem { id: string; kind: ActivityKind; title: string; description: string; occurredAt: string; read: boolean;
  /** Who did it: their name opens their profile card (T-344). */
  actor?: { userId: string; name: string } }

interface ActivityWorkspaceProps {
  items: ActivityItem[];
  selectedId: string | null;
  onSelect?: (id: string) => void;
  onMarkRead?: (id: string) => void;
  onMarkAllRead?: () => void;
  /** "Notification settings" (T-580; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15: Activity, More options,
   * Notification settings): opens Settings at its notifications. */
  onSettings?: () => void;
  /** Opens what the entry is about (the message in its chat or channel, or the team). */
  onOpen?: (id: string) => void;
  unavailable?: boolean;
  /** Not read yet: nothing is said to be empty. */
  loading?: boolean;
  /** The next step while there is no activity (T-995); left out for someone who may not chat. */
  onStartChat?: () => void;
}

const marks = { mention: null, tagMention: TagOutlined, reply: CommentOutlined, reaction: SmileOutlined, call: PhoneOutlined, meeting: CalendarOutlined, other: BellOutlined } as const;

/** Who did it, with the kind of activity in the corner; without a person, the kind alone (T-951). */
function ActivityMark({ item }: { item: ActivityItem }) {
  const Kind = marks[item.kind];
  const kind = Kind ? <Kind aria-hidden="true" /> : <span aria-hidden="true">@</span>;
  if (!item.actor) return <span className="bc-activity-icon">{kind}</span>;
  return <span className="bc-activity-who"><span className="bc-activity-icon" data-tone={toneOf(item.actor.userId)} aria-hidden="true"><PersonPhoto userId={item.actor.userId}>{initials(item.actor.name)}</PersonPhoto></span>
    <span className="bc-activity-kind">{kind}</span></span>;
}

const kinds: ActivityKind[] = ["mention", "tagMention", "reply", "reaction", "call", "meeting", "other"];

/** Activity data and read state are supplied by the caller, not stored by the view. */
export function ActivityWorkspace({ items, selectedId, onSelect, onMarkRead, onMarkAllRead, onSettings, onOpen, unavailable = false, loading = false, onStartChat }: ActivityWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const timeZone = useSession((state) => state.settings.timeZone);
  const hourCycle = useSession((state) => state.settings.hourCycle);
  const narrow = useNarrow();
  const firstUse = items.length === 0 && !unavailable && !loading && <FirstUse screen="activity" icon={<BellOutlined />}>
    {onStartChat && <button type="button" onClick={onStartChat}>{t("people.newChat")}</button>}</FirstUse>;
  const [filter, setFilter] = useState<"all" | "unread" | ActivityKind>("all");
  const [query, setQuery] = useState("");
  // Words match in the title or the text, ignoring case and accents ("hoach" finds "hoạch").
  const fold = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").replace(/đ/g, "d").replace(/Đ/g, "D").toLowerCase();
  const words = fold(query.trim()).split(/\s+/).filter(Boolean);
  const [mobileDetail, setMobileDetail] = useState(Boolean(selectedId));
  const selected = items.find((item) => item.id === selectedId);
  // Tag mentions are mentions too; their own filter shows only them (T-091).
  const visible = items.filter((item) => (filter === "all" || (filter === "unread" ? !item.read
      : filter === "mention" ? item.kind === "mention" || item.kind === "tagMention" : item.kind === filter))
    && (words.length === 0 || words.every((word) => fold(`${item.title} ${item.description}`).includes(word))));
  const hasUnread = items.some((item) => !item.read);
  useEffect(() => { if (selectedId) setMobileDetail(true); }, [selectedId]);
  // The "Activity feed" keys (T-421; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14): "Mark all as read."
  // Ctrl+Alt+K, "See all unread activity." Ctrl+Alt+U, "Filter activity to missed calls." Ctrl+Alt+C, "Filter activity to @ mentions."
  // Ctrl+Alt+M; and "Ctrl+Shift+F works in Activity to open the filter view" (the filter list takes the focus).
  const filterBox = useRef<HTMLSelectElement>(null);
  const markAll = useRef(onMarkAllRead);
  markAll.current = hasUnread ? onMarkAllRead : undefined;
  useEffect(() => {
    if (unavailable) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.metaKey) return;
      if (event.ctrlKey && event.shiftKey && !event.altKey && event.code === "KeyF") {
        event.preventDefault();
        filterBox.current?.focus();
        return;
      }
      if (!event.ctrlKey || !event.altKey || event.shiftKey) return;
      if (event.code === "KeyK") { if (markAll.current) markAll.current(); }
      else if (event.code === "KeyU") setFilter("unread");
      else if (event.code === "KeyC") setFilter("call");
      else if (event.code === "KeyM") setFilter("mention");
      else return;
      event.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [unavailable]);

  function dateLabel(value: string): string {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? "" : dateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short", timeZone: timeZone ?? undefined, hourCycle: hourCycle ?? undefined }).format(date);
  }

  return (
    <div className={`bc-activity ${mobileDetail && selected ? "bc-activity-detail-open" : ""}`}>
      <aside className="bc-activity-list" aria-label={t("activity.listLabel")}>
        <span className="bc-activity-kicker">{t("activity.workspace")}</span><h1>{t("nav.activity")}</h1>
        {unavailable ? <p className="bc-activity-status">{t("activity.unavailable")}</p> : <>
          <div className="bc-activity-toolbar"><label><span className="bc-activity-sr">{t("activity.filter")}</span><select ref={filterBox} value={filter} title="Ctrl+Shift+F" onChange={(event) => setFilter(event.target.value as typeof filter)}><option value="all">{t("activity.all")}</option><option value="unread">{t("activity.unread")}</option>{kinds.map((kind) => <option key={kind} value={kind}>{t(`activity.kind.${kind}`)}</option>)}</select></label><input type="search" className="bc-activity-search" aria-label={t("activity.search")} placeholder={t("activity.search")} value={query} onChange={(event) => setQuery(event.target.value)} />{onMarkAllRead && <button type="button" disabled={!hasUnread} onClick={onMarkAllRead}>{t("activity.markAllRead")}</button>}
            {onSettings && <button type="button" onClick={onSettings}>{t("activity.notificationSettings")}</button>}</div>
          {visible.length === 0 ? (narrow && firstUse) || <p className="bc-activity-status">{loading ? t("app.loading") : items.length === 0 ? t("empty.activity.title") : t("activity.noResults")}</p> : <ul className="bc-activity-items">{visible.map((item) => <li key={item.id}><button type="button" className={`${selectedId === item.id ? "is-selected" : ""}${item.read ? " is-read" : ""}`} aria-current={selectedId === item.id ? "true" : undefined} onClick={() => { onSelect?.(item.id); setMobileDetail(true); }}><ActivityMark item={item} /><span className="bc-activity-copy"><strong>{item.title}</strong>{item.description && !item.title.includes(item.description) && <span>{item.description}</span>}<small>{dateLabel(item.occurredAt)}</small></span>{!item.read && <span className="bc-activity-unread"><span className="bc-activity-sr">{t("activity.unread")}</span></span>}</button></li>)}</ul>}
        </>}
      </aside>
      <section className="bc-activity-detail" aria-label={selected?.title ?? t("shell.content")}>
        {selected ? <>
          <header className="bc-activity-detail-header"><button className="bc-activity-back" type="button" aria-label={t("activity.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button><div><h2>{t(`activity.kind.${selected.kind}`)}</h2><p>{dateLabel(selected.occurredAt)}</p></div></header>
          <article className="bc-activity-card"><h3>{selected.title}</h3><p>{selected.description}</p>{selected.actor && <p className="bc-activity-actor">{t("activity.from")} <PersonName userId={selected.actor.userId} name={selected.actor.name} /></p>}{onOpen && <button type="button" onClick={() => onOpen(selected.id)}>{t("activity.open")}</button>}{!selected.read && onMarkRead && <button type="button" onClick={() => onMarkRead(selected.id)}>{t("activity.markRead")}</button>}</article>
        </> : (!narrow && firstUse) || <div className="bc-activity-empty"><span className="bc-activity-empty-icon"><BellOutlined aria-hidden="true" /></span><h2>{unavailable ? t("activity.unavailableTitle") : t("activity.selectTitle")}</h2><p>{unavailable ? t("activity.unavailable") : t("activity.selectBody")}</p></div>}
      </section>
    </div>
  );
}
