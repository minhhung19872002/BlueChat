import { useQuery } from "@tanstack/react-query";
import { Modal } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { calendarsApi, type SharedEvent } from "../../api/calendars";
import { meetingsApi } from "../../api/meetings";
import { addDays, civilDayOf, monthGrid, sameDay, zonedInstant } from "./calendarDates";

interface Row { at: string; end: string; title: string; owner: string | null; details: string | null }

/** The yyyy-mm-dd of a civil day (a UTC-midnight Date). */
const iso = (day: Date) => day.toISOString().slice(0, 10);

/**
 * Print the calendar (T-563; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15): choose the calendar or
 * "Selected calendars", the time range, and the checkboxes "Mini month" and "Print detailed agenda", then "Print".
 */
export function PrintCalendarDialog({ from, to, timeZone, onClose }: { from: Date; to: Date; timeZone: string; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const shared = useQuery({ queryKey: ["calendars", "shared"], queryFn: calendarsApi.sharedWithMe, staleTime: 60_000 });
  const [start, setStart] = useState(iso(from));
  const [end, setEnd] = useState(iso(addDays(to, -1)));
  const [others, setOthers] = useState<string[]>([]);
  const [miniMonth, setMiniMonth] = useState(false);
  const [detailed, setDetailed] = useState(false);
  const [sheet, setSheet] = useState<{ days: { day: Date; rows: Row[] }[]; first: Date } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (!sheet) return;
    const done = () => { setSheet(null); onClose(); };
    window.addEventListener("afterprint", done, { once: true });
    window.print();
    return () => window.removeEventListener("afterprint", done);
  }, [sheet, onClose]);
  const time = new Intl.DateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone });
  const dayName = new Intl.DateTimeFormat(i18n.language, { weekday: "long", day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });
  const print = async () => {
    setFailed(false);
    const first = new Date(`${start}T00:00:00Z`);
    const last = new Date(`${end}T00:00:00Z`);
    if (Number.isNaN(first.getTime()) || Number.isNaN(last.getTime()) || last < first) { setFailed(true); return; }
    const [rangeFrom, rangeTo] = [zonedInstant(first, 0, timeZone), zonedInstant(addDays(last, 1), 0, timeZone)];
    try {
      const mine = await meetingsApi.list(rangeFrom, rangeTo);
      const calendars = (shared.data ?? []).filter((c) => others.includes(c.userId));
      const theirs = await Promise.all(calendars.map((c) => calendarsApi.events(c.userId, rangeFrom, rangeTo)
        .then((list: SharedEvent[]) => list.map((e) => ({ at: e.startAt, end: e.endAt, title: e.title ?? t("calendar.otherBusy"), owner: c.displayName,
          details: e.attendees && e.attendees.length > 0 ? e.attendees.join(", ") : null })))));
      const rows: Row[] = [...mine.filter((m) => !m.cancelled).map((m) => ({ at: m.startAt, end: m.endAt, title: m.title, owner: null,
        details: m.invitees.map((i) => i.displayName ?? i.email ?? "").filter(Boolean).join(", ") || null })), ...theirs.flat()]
        .sort((a, b) => a.at.localeCompare(b.at));
      const days = [];
      for (let day = first; day <= last; day = addDays(day, 1)) {
        days.push({ day, rows: rows.filter((r) => sameDay(civilDayOf(new Date(r.at), timeZone), day)) });
      }
      setSheet({ days, first });
    } catch {
      setFailed(true);
    }
  };
  return <>
    <Modal open={!sheet} title={t("calendar.printTitle")} onCancel={onClose} onOk={() => void print()} okText={t("calendar.print")} cancelText={t("chat.cancel")}>
      <fieldset className="bc-calendar-print-options">
        <legend>{t("calendar.printCalendars")}</legend>
        <label><input type="checkbox" checked disabled />{t("calendar.mine")}</label>
        {(shared.data ?? []).map((c) => <label key={c.userId}><input type="checkbox" checked={others.includes(c.userId)}
          onChange={() => setOthers((list) => list.includes(c.userId) ? list.filter((o) => o !== c.userId) : [...list, c.userId])} />{c.displayName}</label>)}
      </fieldset>
      <label>{t("calendar.printFrom")}<input type="date" value={start} onChange={(e) => setStart(e.target.value)} /></label>
      <label>{t("calendar.printTo")}<input type="date" value={end} onChange={(e) => setEnd(e.target.value)} /></label>
      <label><input type="checkbox" checked={miniMonth} onChange={(e) => setMiniMonth(e.target.checked)} />{t("calendar.miniMonth")}</label>
      <label><input type="checkbox" checked={detailed} onChange={(e) => setDetailed(e.target.checked)} />{t("calendar.detailedAgenda")}</label>
      {failed && <p role="alert">{t("calendar.printFailed")}</p>}
    </Modal>
    {sheet && <div className="bc-print-sheet" aria-label={t("calendar.printTitle")} role="document">
      {miniMonth && <table className="bc-print-minimonth"><tbody>
        {Array.from({ length: 6 }, (_, week) => <tr key={week}>{monthGrid(sheet.first, 1).slice(week * 7, week * 7 + 7).map((d) =>
          <td key={d.toISOString()} className={d.getUTCMonth() === sheet.first.getUTCMonth() ? "" : "is-other"}>{d.getUTCDate()}</td>)}</tr>)}
      </tbody></table>}
      {sheet.days.map(({ day, rows }) => <section key={day.toISOString()}>
        <h2>{dayName.format(day)}</h2>
        {rows.length === 0 ? <p>{t("calendar.otherFree")}</p> : <ul>{rows.map((r) => <li key={`${r.owner ?? ""}|${r.at}|${r.title}`}>
          <span>{time.format(new Date(r.at))}–{time.format(new Date(r.end))}</span> <strong>{r.title}</strong>{r.owner && <em> · {r.owner}</em>}
          {detailed && r.details && <div className="bc-print-details">{r.details}</div>}
        </li>)}</ul>}
      </section>)}
    </div>}
  </>;
}
