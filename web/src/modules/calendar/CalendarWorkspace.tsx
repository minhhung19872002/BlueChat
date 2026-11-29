import { CalendarOutlined, LeftOutlined, RightOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { localeWeekStart } from "../../format";
import { useSession } from "../../store/session";
import { addDays, civilToday, sameDay, startOfWeek } from "./calendarDates";
import "./CalendarWorkspace.css";

/** Date navigation works independently of meeting data. Dates respect the chosen time zone and first weekday. */
export function CalendarWorkspace() {
  const { t, i18n } = useTranslation();
  const timeZone = useSession((s) => s.settings.timeZone);
  const configuredWeekStart = useSession((s) => s.settings.weekStart);
  const today = civilToday(new Date(), timeZone);
  const [selection, setSelection] = useState(() => civilToday(new Date(), timeZone));
  const firstDay = configuredWeekStart ?? localeWeekStart(i18n.language);
  const week = startOfWeek(selection, firstDay);
  const format = (date: Date, options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(date);
  const fullDate = (date: Date) => format(date, { dateStyle: "full" });

  return (
    <div className="bc-calendar">
      <header className="bc-calendar-header">
        <div><span className="bc-calendar-kicker">{t("calendar.workspace")}</span><h1>{t("nav.calendar")}</h1></div>
        <div className="bc-calendar-controls">
          <button type="button" onClick={() => setSelection(today)}>{t("calendar.today")}</button>
          <button type="button" aria-label={t("calendar.previousWeek")} onClick={() => setSelection((day) => addDays(day, -7))}><LeftOutlined aria-hidden="true" /></button>
          <button type="button" aria-label={t("calendar.nextWeek")} onClick={() => setSelection((day) => addDays(day, 7))}><RightOutlined aria-hidden="true" /></button>
        </div>
      </header>
      <div className="bc-calendar-body">
        <div className="bc-calendar-range"><div><h2>{format(week, { day: "numeric", month: "long" })} – {format(addDays(week, 6), { day: "numeric", month: "long", year: "numeric" })}</h2><p>{t("calendar.timeZone", { zone: timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone })}</p></div></div>
        <div className="bc-calendar-days" role="group" aria-label={t("calendar.chooseDay")}>
          {Array.from({ length: 7 }, (_, index) => {
            const day = addDays(week, index);
            return <button key={day.toISOString()} type="button" className={sameDay(day, selection) ? "is-selected" : ""} aria-label={fullDate(day)} aria-pressed={sameDay(day, selection)} onClick={() => setSelection(day)}><span>{format(day, { weekday: "short" })}</span><strong>{format(day, { day: "numeric" })}</strong>{sameDay(day, today) && <span className="bc-calendar-today">{t("calendar.today")}</span>}</button>;
          })}
        </div>
        <section className="bc-calendar-agenda" aria-label={fullDate(selection)}>
          <div className="bc-calendar-agenda-title"><div><span>{t("calendar.selectedDay")}</span><h3>{fullDate(selection)}</h3></div></div>
          <div className="bc-calendar-unavailable"><span className="bc-calendar-icon"><CalendarOutlined aria-hidden="true" /></span><h4>{t("calendar.unavailableTitle")}</h4><p>{t("calendar.unavailableBody")}</p></div>
        </section>
      </div>
    </div>
  );
}
