import { daysOf, spanText } from "./wholeDays";
import { useQuery } from "@tanstack/react-query";
import { Modal } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { calendarsApi, type SharedEvent } from "../../api/calendars";
import { meetingsApi } from "../../api/meetings";
import { myWorkDays, USUAL_WORK_DAYS } from "../../presence/myPresence";
import { addDays, addMonths, civilDayOf, isWorkday, monthGrid, sameDay, startOfWeek, zonedInstant } from "./calendarDates";

/** What to print (T-568): a list of the chosen days, or one day, work week, week or month from the first chosen day. */
export const PRINT_VIEWS = ["agenda", "day", "workWeek", "week", "month"] as const;
export type PrintView = (typeof PRINT_VIEWS)[number];

/** The days a view prints, from the first chosen day (the agenda prints first..last); a work week has the days I work (T-361). */
export function printDays(view: PrintView, first: Date, last: Date, workDays = USUAL_WORK_DAYS): Date[] {
  const [from, count] = view === "day" ? [first, 1] : view === "week" || view === "workWeek" ? [startOfWeek(first, 1), 7]
    : view === "month" ? [new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth(), 1)), 0] : [first, Math.round((last.getTime() - first.getTime()) / 86_400_000) + 1];
  const days = view === "month" ? Math.round((addMonths(from, 1).getTime() - from.getTime()) / 86_400_000) : count;
  return Array.from({ length: days }, (_, i) => addDays(from, i)).filter((day) => view !== "workWeek" || isWorkday(day, workDays));
}

interface Row { at: string; end: string; title: string; owner: string | null; details: string | null; allDay?: boolean; zone?: string | null }
const spanned = (r: Row) => ({ startAt: r.at, endAt: r.end, allDay: r.allDay, timeZone: r.zone });

/** The yyyy-mm-dd of a civil day (a UTC-midnight Date). */
const iso = (day: Date) => day.toISOString().slice(0, 10);

/**
 * Print the calendar (T-563; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15): choose the calendar or
 * "Selected calendars", the time range, and the checkboxes "Mini month" and "Print detailed agenda", then "Print". T-568: the "View"; for Week
 * or Work week, "Layout to choose the orientation of your calendar"; and "Time range", which hours of the schedule to print.
 */
export function PrintCalendarDialog({ from, to, timeZone, onClose }: { from: Date; to: Date; timeZone: string; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const shared = useQuery({ queryKey: ["calendars", "shared"], queryFn: calendarsApi.sharedWithMe, staleTime: 60_000 });
  const [start, setStart] = useState(iso(from));
  const [end, setEnd] = useState(iso(addDays(to, -1)));
  const [others, setOthers] = useState<string[]>([]);
  const [miniMonth, setMiniMonth] = useState(false);
  const [detailed, setDetailed] = useState(false);
  const [view, setView] = useState<PrintView>("agenda");
  const [landscape, setLandscape] = useState(false);
  const [hours, setHours] = useState<[number, number]>([0, 24]);
  const [sheet, setSheet] = useState<{ days: { day: Date; rows: Row[] }[]; first: Date; columns: boolean; landscape: boolean } | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    if (!sheet) return;
    const done = () => { setSheet(null); onClose(); };
    window.addEventListener("afterprint", done, { once: true });
    window.print();
    return () => window.removeEventListener("afterprint", done);
  }, [sheet, onClose]);
  const time = dateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone });
  const dayName = dateTimeFormat(i18n.language, { weekday: "long", day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });
  const print = async () => {
    setFailed(false);
    const chosen = new Date(`${start}T00:00:00Z`);
    const chosenLast = view === "agenda" ? new Date(`${end}T00:00:00Z`) : chosen;
    if (Number.isNaN(chosen.getTime()) || Number.isNaN(chosenLast.getTime()) || chosenLast < chosen || hours[1] <= hours[0]) { setFailed(true); return; }
    const printed = printDays(view, chosen, chosenLast, myWorkDays());
    const [first, last] = [printed[0]!, printed[printed.length - 1]!];
    const [rangeFrom, rangeTo] = [zonedInstant(first, 0, timeZone), zonedInstant(addDays(last, 1), 0, timeZone)];
    try {
      const mine = await meetingsApi.list(rangeFrom, rangeTo);
      const calendars = (shared.data ?? []).filter((c) => others.includes(c.userId));
      const theirs = await Promise.all(calendars.map((c) => calendarsApi.events(c.userId, rangeFrom, rangeTo)
        .then((list: SharedEvent[]) => list.map((e) => ({ at: e.startAt, end: e.endAt, allDay: e.allDay, zone: e.timeZone, title: e.title ?? t("calendar.otherBusy"), owner: c.displayName,
          details: e.attendees && e.attendees.length > 0 ? e.attendees.join(", ") : null })))));
      const rows: Row[] = [...mine.filter((m) => !m.cancelled).map((m) => ({ at: m.startAt, end: m.endAt, allDay: m.allDay, zone: m.timeZone, title: m.title, owner: null,
        details: m.invitees.map((i) => i.displayName ?? i.email ?? "").filter(Boolean).join(", ") || null })), ...theirs.flat()]
        .sort((a, b) => a.at.localeCompare(b.at));
      // Only what falls in the chosen hours of each day.
      const days = printed.map((day) => {
        const [opens, closes] = [zonedInstant(day, hours[0] * 60, timeZone).getTime(), zonedInstant(day, hours[1] * 60, timeZone).getTime()];
        return { day, rows: rows.filter((r) => {
          const { first: from, last: until } = daysOf(spanned(r), timeZone);
          return r.allDay && from <= day && day <= until;
        }).concat(rows.filter((r) => !r.allDay && sameDay(civilDayOf(new Date(r.at), timeZone), day)
          && new Date(r.end).getTime() > opens && new Date(r.at).getTime() < closes)) };
      });
      const weekly = view === "week" || view === "workWeek";
      setSheet({ days, first, columns: weekly, landscape: weekly && landscape });
    } catch {
      setFailed(true);
    }
  };
  return <>
    <Modal className="bc-calendar-form" open={!sheet} title={t("calendar.printTitle")} onCancel={onClose} onOk={() => void print()} okText={t("calendar.print")} cancelText={t("chat.cancel")}>
      <fieldset className="bc-calendar-print-options">
        <legend>{t("calendar.printCalendars")}</legend>
        <label><input type="checkbox" checked disabled />{t("calendar.mine")}</label>
        {(shared.data ?? []).map((c) => <label key={c.userId}><input type="checkbox" checked={others.includes(c.userId)}
          onChange={() => setOthers((list) => list.includes(c.userId) ? list.filter((o) => o !== c.userId) : [...list, c.userId])} />{c.displayName}</label>)}
      </fieldset>
      <label>{t("calendar.printView")}<select value={view} onChange={(e) => setView(e.target.value as PrintView)}>
        {PRINT_VIEWS.map((v) => <option key={v} value={v}>{t(`calendar.printView_${v}`)}</option>)}</select></label>
      {(view === "week" || view === "workWeek") && <label>{t("calendar.printLayout")}<select value={landscape ? "landscape" : "portrait"}
        onChange={(e) => setLandscape(e.target.value === "landscape")}>
        <option value="portrait">{t("calendar.printPortrait")}</option><option value="landscape">{t("calendar.printLandscape")}</option></select></label>}
      <label>{t("calendar.printFrom")}<input type="date" value={start} onChange={(e) => setStart(e.target.value)} /></label>
      {view === "agenda" && <label>{t("calendar.printTo")}<input type="date" value={end} onChange={(e) => setEnd(e.target.value)} /></label>}
      <label>{t("calendar.printHoursFrom")}<select value={hours[0]} onChange={(e) => setHours([Number(e.target.value), hours[1]])}>
        {Array.from({ length: 24 }, (_, h) => <option key={h} value={h}>{`${String(h).padStart(2, "0")}:00`}</option>)}</select></label>
      <label>{t("calendar.printHoursTo")}<select value={hours[1]} onChange={(e) => setHours([hours[0], Number(e.target.value)])}>
        {Array.from({ length: 24 }, (_, h) => h + 1).map((h) => <option key={h} value={h}>{`${String(h).padStart(2, "0")}:00`}</option>)}</select></label>
      <label><input type="checkbox" checked={miniMonth} onChange={(e) => setMiniMonth(e.target.checked)} />{t("calendar.miniMonth")}</label>
      <label><input type="checkbox" checked={detailed} onChange={(e) => setDetailed(e.target.checked)} />{t("calendar.detailedAgenda")}</label>
      {failed && <p role="alert">{t("calendar.printFailed")}</p>}
    </Modal>
    {sheet && <div className={`bc-print-sheet${sheet.columns ? " is-columns" : ""}`} aria-label={t("calendar.printTitle")} role="document"
      data-orientation={sheet.landscape ? "landscape" : "portrait"}>
      {sheet.landscape && <style>{"@page { size: landscape; }"}</style>}
      {miniMonth && <table className="bc-print-minimonth"><tbody>
        {Array.from({ length: 6 }, (_, week) => <tr key={week}>{monthGrid(sheet.first, 1).slice(week * 7, week * 7 + 7).map((d) =>
          <td key={d.toISOString()} className={d.getUTCMonth() === sheet.first.getUTCMonth() ? "" : "is-other"}>{d.getUTCDate()}</td>)}</tr>)}
      </tbody></table>}
      {sheet.days.map(({ day, rows }) => <section key={day.toISOString()}>
        <h2>{dayName.format(day)}</h2>
        {rows.length === 0 ? <p>{t("calendar.otherFree")}</p> : <ul>{rows.map((r) => <li key={`${r.owner ?? ""}|${r.at}|${r.title}`}>
          <span>{r.allDay ? spanText(spanned(r), timeZone, i18n.language, t) : `${time.format(new Date(r.at))}–${time.format(new Date(r.end))}`}</span> <strong>{r.title}</strong>{r.owner && <em> · {r.owner}</em>}
          {detailed && r.details && <div className="bc-print-details">{r.details}</div>}
        </li>)}</ul>}
      </section>)}
    </div>}
  </>;
}
