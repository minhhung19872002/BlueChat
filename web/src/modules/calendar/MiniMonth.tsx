import { LeftOutlined, RightOutlined } from "@ant-design/icons";
import { useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { addMonths, monthGrid, sameDay } from "./calendarDates";

/**
 * The calendar's navigation pane (T-778; Microsoft Support "Get started with the Microsoft Teams calendar": "Select Show navigation pane
 * ... to see the mini-month view, view other people's calendars, create calendar groups, and more."): a small month to jump to a day, with
 * its own previous/next month. Days are civil dates at UTC midnight, as in the rest of the calendar.
 */
export function MiniMonth({ selection, today, firstDay, onPick, children }: { selection: Date; today: Date; firstDay: number; onPick: (day: Date) => void;
  /** More of the pane below the month, such as the calendars shown (T-857). */
  children?: ReactNode }) {
  const { t, i18n } = useTranslation();
  const [month, setMonth] = useState(selection);
  // Follows the main calendar when it moves to another month.
  useEffect(() => setMonth(selection), [selection]);
  const format = (date: Date, options: Intl.DateTimeFormatOptions) => dateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(date);
  const grid = monthGrid(month, firstDay);
  const title = format(month, { month: "long", year: "numeric" });
  return <nav className="bc-minimonth" aria-label={t("calendar.navigationPane")}>
    <div className="bc-minimonth-head">
      <strong>{title}</strong>
      <button type="button" aria-label={t("calendar.previousMonth")} onClick={() => setMonth((m) => addMonths(m, -1))}><LeftOutlined aria-hidden="true" /></button>
      <button type="button" aria-label={t("calendar.nextMonth")} onClick={() => setMonth((m) => addMonths(m, 1))}><RightOutlined aria-hidden="true" /></button>
    </div>
    <div className="bc-minimonth-grid" role="grid" aria-label={title}>
      {grid.slice(0, 7).map((day) => <span key={`h-${day.toISOString()}`} role="columnheader">{format(day, { weekday: "narrow" })}</span>)}
      {grid.map((day) => <button key={day.toISOString()} type="button" role="gridcell" aria-selected={sameDay(day, selection)}
        aria-label={format(day, { weekday: "long", day: "numeric", month: "long", year: "numeric" })}
        className={[sameDay(day, selection) ? "is-selected" : "", sameDay(day, today) ? "is-today" : "",
          day.getUTCMonth() !== month.getUTCMonth() ? "is-outside" : ""].filter(Boolean).join(" ")}
        onClick={() => onPick(day)}>{day.getUTCDate()}</button>)}
    </div>
    {children}
  </nav>;
}
