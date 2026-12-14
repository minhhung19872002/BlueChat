import { useQueries, useQuery } from "@tanstack/react-query";
import { Modal } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { calendarsApi, type SharedEvent } from "../../api/calendars";
import type { CalendarAccess } from "../../api/types";
import { useSession } from "../../store/session";
import { usePeopleSearch } from "../calls/peopleSearch";

const LEVELS: CalendarAccess[] = ["busy", "titles", "details"];

/**
 * Share my calendar (T-557; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15): people in my organisation,
 * each with "Can view when I'm busy", "Can view titles and locations" or "Can view all details".
 */
export function ShareCalendarDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const settings = useSession((s) => s.settings);
  const setSettings = useSession((s) => s.setSettings);
  const [shares, setShares] = useState<Record<string, CalendarAccess>>(settings.calendarShares ?? {});
  const [query, setQuery] = useState("");
  const [failed, setFailed] = useState(false);
  const ids = Object.keys(shares);
  const found = usePeopleSearch(query).filter((p) => !ids.includes(p.userId));
  const names = useQueries({ queries: ids.map((id) => ({ queryKey: ["people", id], queryFn: () => api.person(id), staleTime: 300_000 })) });
  const save = () => {
    setFailed(false);
    void api.saveSettings({ ...settings, calendarShares: shares }).then((next) => { setSettings(next); onClose(); }).catch(() => setFailed(true));
  };
  return <Modal open title={t("calendar.shareTitle")} onCancel={onClose} onOk={save} okText={t("calendar.share")} cancelText={t("chat.cancel")}>
    {ids.length > 0 && <ul className="bc-calendar-shares">{ids.map((id, index) => {
      const name = names[index]?.data?.displayName ?? t("app.loading");
      return <li key={id}>{name}
        <select aria-label={t("calendar.accessFor", { name })} value={shares[id]}
          onChange={(e) => setShares((all) => ({ ...all, [id]: e.target.value as CalendarAccess }))}>
          {LEVELS.map((level) => <option key={level} value={level}>{t(`calendar.access.${level}`)}</option>)}
        </select>
        <button type="button" aria-label={t("calendar.stopSharing", { name })}
          onClick={() => setShares((all) => Object.fromEntries(Object.entries(all).filter(([other]) => other !== id)))}>×</button>
      </li>;
    })}</ul>}
    <label>{t("calendar.shareWith")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
    {found.length > 0 && <ul>{found.slice(0, 8).map((p) => <li key={p.userId}>
      <button type="button" onClick={() => { setShares((all) => ({ ...all, [p.userId]: "busy" })); setQuery(""); }}>
        {t("calendar.addPerson", { name: p.displayName })}</button></li>)}</ul>}
    {failed && <p role="alert">{t("calendar.shareFailed")}</p>}
  </Modal>;
}

/**
 * Calendars shared with me, shown alongside mine for the selected day (T-557; Microsoft Support "View multiple calendars in Microsoft
 * Teams", read 2026-12-15: "select multiple different calendars to view those schedules alongside your own"). The ones I tick are
 * remembered on this device.
 */
export function OtherCalendars({ from, to, timeZone, onDay }: { from: Date; to: Date; timeZone: string; onDay: (e: SharedEvent) => boolean }) {
  const { t, i18n } = useTranslation();
  const shared = useQuery({ queryKey: ["calendars", "shared"], queryFn: calendarsApi.sharedWithMe, staleTime: 60_000 });
  const [shown, setShownState] = useState<string[]>(() => {
    try { return JSON.parse(localStorage.getItem("bc.calendar.others") ?? "[]") as string[]; } catch { return []; }
  });
  const toggle = (id: string) => setShownState((all) => {
    const next = all.includes(id) ? all.filter((o) => o !== id) : [...all, id];
    localStorage.setItem("bc.calendar.others", JSON.stringify(next));
    return next;
  });
  const calendars = (shared.data ?? []).filter((c) => shown.includes(c.userId));
  const events = useQueries({ queries: calendars.map((c) => ({
    queryKey: ["calendars", c.userId, from.toISOString(), to.toISOString()], queryFn: () => calendarsApi.events(c.userId, from, to) })) });
  if ((shared.data ?? []).length === 0) return null;
  const time = new Intl.DateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone });
  return <section className="bc-calendar-others" aria-label={t("calendar.otherCalendars")}>
    <h2>{t("calendar.otherCalendars")}</h2>
    <div role="group" aria-label={t("calendar.otherCalendars")}>
      {(shared.data ?? []).map((c) => <label key={c.userId}><input type="checkbox" checked={shown.includes(c.userId)} onChange={() => toggle(c.userId)} />
        {c.displayName}</label>)}
    </div>
    {calendars.map((c, index) => {
      const day = (events[index]?.data ?? []).filter(onDay);
      return <div key={c.userId} className="bc-calendar-other">
        <h3>{c.displayName}</h3>
        {day.length === 0 ? <p>{t("calendar.otherFree")}</p> : <ul>{day.map((e) => <li key={`${e.startAt}|${e.title ?? ""}`}>
          <span>{time.format(new Date(e.startAt))}–{time.format(new Date(e.endAt))}</span>{" "}
          <strong>{e.title ?? t("calendar.otherBusy")}</strong>
          {e.location && <span> · {e.location}</span>}
          {e.attendees && e.attendees.length > 0 && <span> · {e.attendees.join(", ")}</span>}
        </li>)}</ul>}
      </div>;
    })}
  </section>;
}
