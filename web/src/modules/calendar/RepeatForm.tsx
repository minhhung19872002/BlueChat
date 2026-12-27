import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import { localeWeekStart } from "../../format";
import { useSession } from "../../store/session";
import { cadenceRule, describeDay, describeRepeat, monthDayFor, monthDaysOf, UNITS, WEEKDAYS, weekdayOf, type Cadence, type MonthDay, type RepeatEnd, type Unit, type Weekday } from "./repeat";

/** A whole number between two bounds. While it is typed the field may be empty; the last good number counts until then. */
function NumberField({ value, max, label, disabled, onChange }: { value: number; max: number; label: string; disabled?: boolean; onChange: (value: number) => void }) {
  const [typed, setTyped] = useState<string | null>(null);
  return <input type="number" inputMode="numeric" min={1} max={max} aria-label={label} disabled={disabled} value={typed ?? value}
    onChange={(e) => {
      setTyped(e.target.value);
      const next = Math.round(Number(e.target.value));
      if (next >= 1) onChange(Math.min(max, next));
    }} onBlur={() => setTyped(null)} />;
}

/**
 * How a meeting repeats and until when (T-979; Microsoft Support "Schedule and join a meeting", read 2026-12-26: "choose whether you want the
 * meeting to repeat daily, weekly, monthly, or yearly, or customize a cadence."): for a custom repeat its interval, unit and, by the week, its
 * days, by the month or year whether it keeps the date or the weekday (first to fourth, or the last one: Microsoft Q&A 4704920, read 2026-12-27); its end; then the whole rule in words, with the first day when the chosen one is not among its days.
 */
export function RepeatForm({ custom, cadence, onCadence, end, onEnd, date, firstDay, rule, neverMeets, timeZone }: {
  custom: boolean; cadence: Cadence; onCadence: (cadence: Cadence) => void; end: RepeatEnd; onEnd: (end: RepeatEnd) => void;
  /** The day chosen and the day of the first meeting, "yyyy-mm-dd". */
  date: string; firstDay: string;
  /** The rule with its end; null while it has no meeting. */
  rule: string | null; neverMeets: boolean; timeZone: string;
}) {
  const { t, i18n } = useTranslation();
  const weekStart = useSession((s) => s.settings.weekStart) ?? localeWeekStart(i18n.language);
  const format = (day: Date, options: Intl.DateTimeFormatOptions) => dateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(day);
  const first = new Date(`${firstDay}T00:00:00Z`);
  const chosen = new Date(`${date}T00:00:00Z`);
  const days: Weekday[] = cadence.days ?? (date ? [weekdayOf(new Date(`${date}T00:00:00Z`))] : []);
  const ordered = WEEKDAYS.map((_, i) => WEEKDAYS[(i + weekStart + 6) % 7]!);
  const byDate = rule && !/BYDAY/.test(rule) ? /FREQ=(MONTHLY|YEARLY)/.exec(rule)?.[1] : undefined;
  return <>
    {custom && <fieldset className="bc-meeting-repeat">
      <legend>{t("meeting.repeatEvery")}</legend>
      <div className="bc-meeting-repeat-every">
        <NumberField value={cadence.every} max={99} label={t("meeting.repeatInterval")} onChange={(every) => onCadence({ ...cadence, every })} />
        <select value={cadence.unit} aria-label={t("meeting.repeatUnit")} onChange={(e) => onCadence({ ...cadence, unit: e.target.value as Unit })}>
          {UNITS.map((unit) => <option key={unit} value={unit}>{t(cadence.every === 1 ? `meeting.unit_${unit}` : `meeting.units_${unit}`)}</option>)}
        </select>
      </div>
      {cadence.unit === "WEEKLY" && <div className="bc-meeting-repeat-days" role="group" aria-label={t("meeting.repeatWeekdays")}>
        {ordered.map((code) => {
          const day = new Date(Date.UTC(2024, 0, 1 + WEEKDAYS.indexOf(code)));
          const on = days.includes(code);
          // The last one stays: a week needs a day.
          return <button key={code} type="button" aria-pressed={on} aria-label={format(day, { weekday: "long" })} title={format(day, { weekday: "long" })}
            aria-disabled={on && days.length === 1} onClick={() => { if (!on || days.length > 1) onCadence({ ...cadence, days: on ? days.filter((d) => d !== code) : [...days, code] }); }}>
            {format(day, { weekday: "short" })}</button>;
        })}
      </div>}
      {(cadence.unit === "MONTHLY" || cadence.unit === "YEARLY") && date && <select value={monthDayFor(cadence.on, chosen)} aria-label={t("meeting.repeatMonthDay")}
        onChange={(e) => onCadence({ ...cadence, on: e.target.value as MonthDay })}>
        {monthDaysOf(chosen).map((on) => <option key={on} value={on}>
          {t("meeting.repeatOnDay", { on: describeDay(cadenceRule({ ...cadence, on }, chosen), chosen, t, i18n.language) })}</option>)}
      </select>}
    </fieldset>}
    <fieldset className="bc-meeting-repeat">
      <legend>{t("meeting.repeatEnds")}</legend>
      <label><input type="radio" name="bc-repeat-end" checked={end.kind === "never"} onChange={() => onEnd({ kind: "never" })} />{t("meeting.repeatNever")}</label>
      <label><input type="radio" name="bc-repeat-end" checked={end.kind === "count"} onChange={() => onEnd({ kind: "count", count: 10 })} />
        {t("meeting.repeatAfter")}
        <NumberField value={end.kind === "count" ? end.count : 10} max={999} label={t("meeting.repeatCount")} disabled={end.kind !== "count"} onChange={(count) => onEnd({ kind: "count", count })} />
        {t("meeting.repeatTimes")}</label>
      <label><input type="radio" name="bc-repeat-end" checked={end.kind === "until"} onChange={() => onEnd({ kind: "until", day: firstDay })} />
        {t("meeting.repeatOn")}
        <input type="date" aria-label={t("meeting.repeatUntil")} disabled={end.kind !== "until"} min={firstDay}
          value={end.kind === "until" ? end.day : firstDay} onChange={(e) => onEnd({ kind: "until", day: e.target.value })} /></label>
    </fieldset>
    {neverMeets && date && <p role="alert">{t("meeting.repeatEmpty")}</p>}
    {rule && <p className="bc-meeting-note" aria-live="polite">
      {describeRepeat(rule, first, timeZone, t, i18n.language)}.
      {firstDay !== date && <> {t("meeting.repeatFirst", { date: format(first, { weekday: "long", day: "numeric", month: "long" }) })}</>}
      {byDate === "YEARLY" && first.getUTCDate() === 29 && first.getUTCMonth() === 1 && <> {t("meeting.repeatLeapYears")}</>}
      {byDate === "MONTHLY" && first.getUTCDate() > 28 && <> {t("meeting.repeatShortMonths", { day: first.getUTCDate() })}</>}
    </p>}
  </>;
}
