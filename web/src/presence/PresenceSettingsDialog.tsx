import { Modal, Tabs } from "antd";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { presenceApi, type MyPresence } from "../api/presence";
import type { Person } from "../api/types";
import { formatShortDateTime } from "../format";
import { useSession } from "../store/session";
import { rememberPresence } from "./presenceStore";
import { SETTABLE, WORK_LOCATIONS, statusLabelKey, workLocationLabelKey } from "./StatusMenu";

const DURATIONS = ["30m", "1h", "2h", "today", "week"] as const;

/** When a status chosen "for" a while goes back to automatic (BlueChat's choices). */
export function durationEnd(choice: (typeof DURATIONS)[number], now = new Date()): string {
  const minutes = choice === "30m" ? 30 : choice === "1h" ? 60 : choice === "2h" ? 120 : 0;
  if (minutes) return new Date(now.getTime() + minutes * 60_000).toISOString();
  const end = new Date(now);
  if (choice === "week") end.setDate(end.getDate() + ((7 - end.getDay()) % 7)); // to the end of Sunday
  end.setHours(23, 59, 59, 0);
  return end.toISOString();
}

/** A local date-time input value ("2026-12-06T09:30") from an ISO instant, and back. */
const toLocalInput = (iso: string | null) => {
  if (!iso) return "";
  const d = new Date(iso);
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
};
const fromLocalInput = (value: string) => (value ? new Date(value).toISOString() : null);

/**
 * Status settings (T-102, T-104, T-105): a status for a while ("Duration"), out of office with dates and a message, and the
 * people whose messages and calls still come through in Do not disturb ("priority access").
 */
export function PresenceSettingsDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const [mine, setMine] = useState<MyPresence | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => { void presenceApi.me().then(setMine).catch(() => setFailed(true)); }, []);
  const apply = (work: Promise<MyPresence>) => {
    setFailed(false);
    return work.then((result) => { setMine(result); rememberPresence(result.presence); }).catch(() => setFailed(true));
  };
  return <Modal open title={t("presence.settings")} onCancel={onClose} footer={null} width={560}>
    {failed && <p role="alert">{t("presence.failed")}</p>}
    {mine && <Tabs items={[
      { key: "duration", label: t("presence.duration"), children: <DurationTab mine={mine} apply={apply} /> },
      { key: "ooo", label: t("presence.outOfOffice"), children: <OutOfOfficeTab mine={mine} apply={apply} /> },
      { key: "priority", label: t("presence.priority"), children: <PriorityTab mine={mine} apply={apply} /> },
      { key: "week", label: t("presence.workWeek"), children: <WorkWeekTab mine={mine} apply={apply} /> },
    ]} />}
  </Modal>;
}

type Tab = { mine: MyPresence; apply: (work: Promise<MyPresence>) => Promise<void> };

function DurationTab({ mine, apply }: Tab) {
  const { t, i18n } = useTranslation();
  const settings = useSession((s) => s.settings);
  const [status, setStatus] = useState<number>(mine.setStatus ?? SETTABLE[1]!);
  const [duration, setDuration] = useState<(typeof DURATIONS)[number]>("1h");
  return <form className="bc-presence-form" onSubmit={(e) => { e.preventDefault(); void apply(presenceApi.setStatus(status, durationEnd(duration))); }}>
    {mine.setStatusUntil && <p>{t("presence.until", { status: t(statusLabelKey(mine.setStatus ?? 0)), time: formatShortDateTime(new Date(mine.setStatusUntil), i18n.language, settings) })}</p>}
    <label>{t("presence.status")}
      <select value={status} onChange={(e) => setStatus(Number(e.target.value))}>
        {SETTABLE.map((s) => <option key={s} value={s}>{t(statusLabelKey(s))}</option>)}
      </select></label>
    <label>{t("presence.resetAfter")}
      <select value={duration} onChange={(e) => setDuration(e.target.value as (typeof DURATIONS)[number])}>
        {DURATIONS.map((d) => <option key={d} value={d}>{t(`presence.durations.${d}`)}</option>)}
      </select></label>
    <button type="submit" className="bc-primary">{t("presence.done")}</button>
  </form>;
}

function OutOfOfficeTab({ mine, apply }: Tab) {
  const { t } = useTranslation();
  const [on, setOn] = useState(mine.outOfOfficeStart !== null);
  const [start, setStart] = useState(toLocalInput(mine.outOfOfficeStart ?? new Date().toISOString()));
  const [end, setEnd] = useState(toLocalInput(mine.outOfOfficeEnd));
  const [message, setMessage] = useState(mine.presence.outOfOfficeMessage ?? "");
  const invalid = on && (!start || (end !== "" && new Date(end) <= new Date(start)));
  return <form className="bc-presence-form" onSubmit={(e) => {
    e.preventDefault();
    void apply(on ? presenceApi.setOutOfOffice(fromLocalInput(start), fromLocalInput(end), message.trim() || null) : presenceApi.setOutOfOffice(null, null, null));
  }}>
    <label className="bc-presence-check"><input type="checkbox" checked={on} onChange={(e) => setOn(e.target.checked)} />{t("presence.oooOn")}</label>
    {on && <>
      <label>{t("presence.oooStart")}<input type="datetime-local" value={start} onChange={(e) => setStart(e.target.value)} /></label>
      <label>{t("presence.oooEnd")}<input type="datetime-local" value={end} onChange={(e) => setEnd(e.target.value)} /></label>
      <label>{t("presence.oooMessage")}<textarea value={message} maxLength={280} rows={3} onChange={(e) => setMessage(e.target.value)} /></label>
    </>}
    {invalid && <p role="alert">{t("presence.oooInvalid")}</p>}
    <button type="submit" className="bc-primary" disabled={invalid}>{t("presence.save")}</button>
  </form>;
}

function PriorityTab({ mine, apply }: Tab) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<Person[]>([]);
  const [names, setNames] = useState<Record<string, string>>(mine.priorityNames ?? {});
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    void api.people(query.trim()).then((list) => { if (live) setFound(list); }).catch(() => undefined);
    return () => { live = false; };
  }, [query]);
  useEffect(() => setNames((n) => ({ ...n, ...(mine.priorityNames ?? {}) })), [mine.priorityNames]);
  const save = (ids: string[]) => apply(presenceApi.setPriority(ids));
  return <div className="bc-presence-form">
    <p>{t("presence.priorityIntro")}</p>
    <ul aria-label={t("presence.priority")}>{mine.priorityAccess.map((id) => <li key={id}>{names[id] ?? "…"}{" "}
      <button type="button" onClick={() => void save(mine.priorityAccess.filter((x) => x !== id))}>{t("presence.remove")}</button></li>)}</ul>
    <label>{t("presence.addPerson")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
    <ul>{found.filter((p) => !mine.priorityAccess.includes(p.userId)).map((p) => <li key={p.userId}>{p.displayName}{" "}
      <button type="button" onClick={() => { setNames((n) => ({ ...n, [p.userId]: p.displayName })); setQuery(""); void save([...mine.priorityAccess, p.userId]); }}>
        {t("presence.add")}</button></li>)}</ul>
  </div>;
}

/** This device's time zone, which my usual week is read in (T-479). */
const localTimeZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";

/**
 * My usual week (T-479): a work location for each day, shown from Monday, kept Sunday first as the API keeps it. A location set
 * for today from the profile menu wins over it.
 */
function WorkWeekTab({ mine, apply }: Tab) {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState<(number | null)[]>(() => mine.workPlan?.length === 7 ? [...mine.workPlan] : Array<number | null>(7).fill(null));
  // 4 January 2026 is a Sunday: its week names the days in the app's language.
  const dayName = (index: number) => new Date(2026, 0, 4 + index).toLocaleDateString(i18n.language, { weekday: "long" });
  const order = [1, 2, 3, 4, 5, 6, 0];
  // "Share your location > People in my organization" (T-776).
  const [share, setShare] = useState(mine.hideWorkLocation !== true);
  return <><form className="bc-presence-form" onSubmit={(e) => {
    e.preventDefault();
    void apply(presenceApi.setWorkPlan(days.some((day) => day !== null) ? days : null, localTimeZone(), share));
  }}>
    <p>{t("presence.workWeekIntro")}</p>
    {order.map((index) => <label key={index}>{dayName(index)}
      <select value={days[index] ?? ""} onChange={(e) => setDays((current) => current.map((day, at) => at === index ? (e.target.value ? Number(e.target.value) : null) : day))}>
        <option value="">{t("presence.workNone")}</option>
        {WORK_LOCATIONS.map((location) => <option key={location} value={location}>{t(workLocationLabelKey(location))}</option>)}
      </select></label>)}
    {mine.workPlanTimeZone && <p className="bc-presence-hint">{t("presence.workWeekZone", { zone: mine.workPlanTimeZone })}</p>}
    <label>{t("presence.shareLocation")}
      <select value={share ? "share" : "hide"} onChange={(e) => setShare(e.target.value === "share")}>
        <option value="share">{t("presence.shareLocationYes")}</option>
        <option value="hide">{t("presence.shareLocationNo")}</option>
      </select></label>
    <button type="submit" className="bc-primary">{t("presence.save")}</button>
  </form>
  <WorkHoursForm mine={mine} apply={apply} dayName={dayName} order={order} />
  </>;
}

const toClock = (minute: number) => `${String(Math.floor(minute / 60) % 24).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;
const fromClock = (value: string) => { const [h, m] = value.split(":").map(Number); return (h ?? 0) * 60 + (m ?? 0); };

/** My work hours (T-482): the same hours on the days I tick, or different hours each day (T-490); others see when it is outside them. */
function WorkHoursForm({ mine, apply, dayName, order }: Tab & { dayName: (index: number) => string; order: number[] }) {
  const { t } = useTranslation();
  const [on, setOn] = useState(mine.workDays != null);
  const [start, setStart] = useState(toClock(mine.workStartMinute ?? 9 * 60));
  const [end, setEnd] = useState(mine.workEndMinute === 1440 ? "24:00" : toClock(mine.workEndMinute ?? 17 * 60));
  const [days, setDays] = useState(mine.workDays ?? 0b0111110);
  const saved = mine.workHoursByDay?.length === 14 || mine.workHoursByDay?.length === 28 ? mine.workHoursByDay : null;
  const [perDay, setPerDay] = useState(saved !== null);
  const clockEnd = (minute: number) => minute === 1440 ? "24:00" : toClock(minute);
  // Each day's own start and end as clock text; a new day starts from the common hours.
  const [spans, setSpans] = useState<[string, string][]>(() => Array.from({ length: 7 }, (_, day) =>
    saved ? [toClock(saved[day * 2]!), clockEnd(saved[day * 2 + 1]!)] : [start, end]));
  // A second range on a day (T-777, "Add work hours"), or null.
  const [extra, setExtra] = useState<([string, string] | null)[]>(() => Array.from({ length: 7 }, (_, day) =>
    saved?.length === 28 && saved[15 + day * 2]! > 0 ? [toClock(saved[14 + day * 2]!), clockEnd(saved[15 + day * 2]!)] : null));
  const minuteEnd = (value: string) => value === "00:00" || value === "24:00" ? 1440 : fromClock(value);
  const endMinute = minuteEnd(end);
  const working = order.filter((index) => (days & (1 << index)) !== 0);
  const badExtra = (index: number) => { const more = extra[index]; return more !== null && more !== undefined
    && (fromClock(more[0]) < minuteEnd(spans[index]![1]) || fromClock(more[0]) >= minuteEnd(more[1])); };
  const invalid = on && (days === 0 || (perDay ? working.some((index) => fromClock(spans[index]![0]) >= minuteEnd(spans[index]![1]) || badExtra(index))
    : fromClock(start) >= endMinute));
  const setSpan = (index: number, part: 0 | 1, value: string) =>
    setSpans((current) => current.map((span, i) => i === index ? (part === 0 ? [value, span[1]] : [span[0], value]) : span));
  const setMore = (index: number, value: [string, string] | null) => setExtra((current) => current.map((more, i) => i === index ? value : more));
  return <form className="bc-presence-form" aria-label={t("presence.workHours")} onSubmit={(e) => {
    e.preventDefault();
    if (!on) { void apply(presenceApi.setWorkHours(null, null, null, null)); return; }
    const seconds = extra.map((more, index) => more && (days & (1 << index)) !== 0 ? [fromClock(more[0]), minuteEnd(more[1])] : [0, 0]);
    const first14 = perDay ? spans.flatMap(([from, to]) => [fromClock(from), minuteEnd(to)]) : null;
    const byDay = first14 && seconds.some(([, to]) => to! > 0) ? [...first14, ...seconds.flat()] : first14;
    // With different hours each day the common hours are those of the first working day, for older readers.
    const first = perDay ? working[0] ?? 1 : null;
    void apply(presenceApi.setWorkHours(first === null ? fromClock(start) : byDay![first * 2]!, first === null ? endMinute : byDay![first * 2 + 1]!,
      days, localTimeZone(), byDay));
  }}>
    <label className="bc-presence-check"><input type="checkbox" checked={on} onChange={(e) => setOn(e.target.checked)} />{t("presence.workHoursOn")}</label>
    {on && <>
      <label className="bc-presence-check"><input type="checkbox" checked={perDay} onChange={(e) => setPerDay(e.target.checked)} />{t("presence.workHoursPerDay")}</label>
      {!perDay && <>
        <label>{t("presence.workHoursStart")}<input type="time" value={start} onChange={(e) => setStart(e.target.value)} /></label>
        <label>{t("presence.workHoursEnd")}<input type="time" value={end === "24:00" ? "00:00" : end} onChange={(e) => setEnd(e.target.value)} /></label>
      </>}
      <fieldset className={`bc-presence-days${perDay ? " is-per-day" : ""}`}><legend>{t("presence.workHoursDays")}</legend>
        {order.map((index) => <div key={index} className="bc-presence-day">
          <label className="bc-presence-check"><input type="checkbox" checked={(days & (1 << index)) !== 0}
            onChange={(e) => setDays((current) => e.target.checked ? current | (1 << index) : current & ~(1 << index))} />{dayName(index)}</label>
          {perDay && (days & (1 << index)) !== 0 && <>
            <input type="time" aria-label={t("presence.workHoursDayStart", { day: dayName(index) })} value={spans[index]![0]}
              onChange={(e) => setSpan(index, 0, e.target.value)} />
            <input type="time" aria-label={t("presence.workHoursDayEnd", { day: dayName(index) })} value={spans[index]![1] === "24:00" ? "00:00" : spans[index]![1]}
              onChange={(e) => setSpan(index, 1, e.target.value)} />
            {extra[index] ? <>
              <input type="time" aria-label={t("presence.workHoursMoreStart", { day: dayName(index) })} value={extra[index]![0]}
                onChange={(e) => setMore(index, [e.target.value, extra[index]![1]])} />
              <input type="time" aria-label={t("presence.workHoursMoreEnd", { day: dayName(index) })} value={extra[index]![1] === "24:00" ? "00:00" : extra[index]![1]}
                onChange={(e) => setMore(index, [extra[index]![0], e.target.value])} />
              <button type="button" onClick={() => setMore(index, null)}>{t("presence.workHoursRemoveMore", { day: dayName(index) })}</button>
            </> : <button type="button" aria-label={t("presence.workHoursAddMore", { day: dayName(index) })}
              onClick={() => { const after = minuteEnd(spans[index]![1]); setMore(index, [toClock(Math.min(after + 60, 1380)), clockEnd(Math.min(after + 180, 1440))]); }}>
              {t("presence.workHoursAdd")}</button>}
          </>}
        </div>)}
      </fieldset>
    </>}
    {invalid && <p role="alert">{t("presence.workHoursInvalid")}</p>}
    <button type="submit" className="bc-primary" disabled={invalid}>{t("presence.saveHours")}</button>
  </form>;
}
