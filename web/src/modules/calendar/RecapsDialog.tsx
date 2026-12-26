import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { meetingsApi, type Meeting } from "../../api/meetings";
import "./CalendarWorkspace.css";

/**
 * My past meetings in one place (T-346), newest first: search by title, only those I attended, only those recorded; each opens its
 * recap. Microsoft Support "What's new in Microsoft Teams", July 2026 (read 2026-12-13): "review past meetings in one place" and filter.
 */
export function RecapsDialog({ onOpen, onClose }: { onOpen: (meeting: Meeting) => void; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const [query, setQuery] = useState("");
  const [attended, setAttended] = useState(false);
  const [recorded, setRecorded] = useState(false);
  // "Missed" and "Followed" (T-613): invited but never joined; answered "Follow".
  const [missed, setMissed] = useState(false);
  const [followed, setFollowed] = useState(false);
  const [opening, setOpening] = useState<string | null>(null);
  const q = query.trim();
  const recaps = useQuery({ queryKey: ["meeting-recaps", q, attended, recorded, missed, followed],
    queryFn: () => meetingsApi.recaps({ q, attended, recorded, missed, followed }) });
  const when = (iso: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso));
  const open = (meetingId: string) => {
    setOpening(meetingId);
    void meetingsApi.get(meetingId).then(onOpen).catch(() => undefined).finally(() => setOpening(null));
  };
  return <div className="bc-meeting-dialog bc-recaps" role="dialog" aria-label={t("recaps.title")}
    onKeyDown={(event) => { if (event.key === "Escape") onClose(); }}>
    <h2>{t("recaps.title")}</h2>
    <div className="bc-recaps-filters">
      <input type="search" aria-label={t("recaps.search")} placeholder={t("recaps.search")} value={query} maxLength={100}
        onChange={(event) => setQuery(event.target.value)} />
      <label><input type="checkbox" checked={attended} onChange={(event) => setAttended(event.target.checked)} /> {t("recaps.attended")}</label>
      <label><input type="checkbox" checked={missed} onChange={(event) => setMissed(event.target.checked)} /> {t("recaps.missed")}</label>
      <label><input type="checkbox" checked={followed} onChange={(event) => setFollowed(event.target.checked)} /> {t("recaps.followed")}</label>
      <label><input type="checkbox" checked={recorded} onChange={(event) => setRecorded(event.target.checked)} /> {t("recaps.recorded")}</label>
    </div>
    {recaps.isLoading ? <p className="bc-chat-status">{t("app.loading")}</p>
      : recaps.isError ? <p role="alert">{t("recaps.failed")}</p>
      : (recaps.data ?? []).length === 0 ? <p className="bc-chat-status">{t("recaps.none")}</p>
      : <ul className="bc-recaps-list" aria-label={t("recaps.title")}>{recaps.data!.map((item) => <li key={item.meetingId}>
        <div>
          <strong>{item.title}</strong>
          <small>{when(item.lastMetAt)}</small>
          <span className="bc-recaps-tags">
            {item.attended && <span>{t("recaps.youAttended")}</span>}
            {item.followed && <span>{t("recaps.youFollow")}</span>}
            {item.hasRecording && <span>{t("recaps.hasRecording")}</span>}
            {item.hasNotes && <span>{t("recaps.hasNotes")}</span>}
          </span>
        </div>
        <button type="button" disabled={opening === item.meetingId} onClick={() => open(item.meetingId)}>{t("recap.open")}</button>
      </li>)}</ul>}
    <div className="bc-meeting-actions"><button type="button" className="bc-primary" onClick={onClose}>{t("call.dismiss")}</button></div>
  </div>;
}
