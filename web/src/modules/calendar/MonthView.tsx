import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { sameDay } from "./calendarDates";

/** One line of a day in the month: mine has no owner; another calendar's has its person and colour (T-1040). */
export interface MonthEntry { key: string; startAt: string; allDay?: boolean; title: string; owner?: string; tone?: string }

/** A month of whole weeks (T-145): each day names its first meetings and counts the rest; a day that is chosen is told below. */
export function MonthView({ days, month, today, selection, timeZone, name, entriesOn, holidaysOf, onPick }: {
  days: Date[]; month: Date; today: Date; selection: Date; timeZone: string;
  /** Whose calendar it is, when several stand side by side. */
  name?: string;
  entriesOn: (day: Date) => MonthEntry[]; holidaysOf: (day: Date) => string[]; onPick: (day: Date) => void;
}) {
  const { t, i18n } = useTranslation();
  // The days are civil dates held in UTC; the times are read in the person's time zone.
  const format = (day: Date, options: Intl.DateTimeFormatOptions) => dateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(day);
  const clock = dateTimeFormat(i18n.language, { timeStyle: "short", timeZone });
  const title = format(month, { month: "long", year: "numeric" });
  return <div className="bc-calendar-month" role="grid" aria-label={name ? `${title}, ${name}` : title}>
    {days.slice(0, 7).map((day) => <div key={`head-${day.toISOString()}`} role="columnheader" className="bc-calendar-month-head">{format(day, { weekday: "short" })}</div>)}
    {days.map((day) => {
      const entries = entriesOn(day).sort((a, b) => Number(b.allDay ?? false) - Number(a.allDay ?? false) || a.startAt.localeCompare(b.startAt));
      const outside = day.getUTCMonth() !== month.getUTCMonth();
      const off = holidaysOf(day);
      const full = format(day, { dateStyle: "full" });
      return <button key={day.toISOString()} type="button" role="gridcell" aria-selected={sameDay(day, selection)}
        className={["bc-calendar-month-day", sameDay(day, selection) ? "is-selected" : "", outside ? "is-outside" : "", sameDay(day, today) ? "is-today" : ""].filter(Boolean).join(" ")}
        aria-label={[entries.length > 0 ? t("calendar.dayWithMeetings", { day: full, count: entries.length }) : full, ...off].join(", ")}
        onClick={() => onPick(day)}>
        <strong>{format(day, { day: "numeric" })}</strong>
        {off.map((holiday) => <span key={holiday} className="bc-calendar-holiday">{holiday}</span>)}
        {entries.slice(0, 2).map((e) => <span key={e.key} className={e.tone ? `bc-calendar-month-item is-other bc-cat-${e.tone}` : "bc-calendar-month-item"}
          title={e.owner ? `${e.owner}: ${e.title}` : undefined}>{e.allDay ? "" : `${clock.format(new Date(e.startAt))} `}{e.title}</span>)}
        {entries.length > 2 && <span className="bc-calendar-month-more">{t("calendar.more", { count: entries.length - 2 })}</span>}
      </button>;
    })}
  </div>;
}
