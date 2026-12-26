import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { dateTimeFormat } from "../../dateFormats";
import type { Meeting } from "../../api/meetings";

/** Minutes a timeline row stands for (T-562); 30 by default. */
export const TIME_SCALES = [60, 30, 15, 10, 5] as const;
export type TimeScale = (typeof TIME_SCALES)[number];

const ROW_PX = 24;

/** Minutes since local midnight of <paramref name="day"/> in the time zone, clamped to the day. */
function minutesInto(instant: Date, day: Date, timeZone: string): number {
  const parts = dateTimeFormat("en-CA", { timeZone, year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hourCycle: "h23" })
    .formatToParts(instant);
  const part = (type: string) => Number(parts.find((p) => p.type === type)?.value ?? 0);
  const local = Date.UTC(part("year"), part("month") - 1, part("day"));
  const dayStart = Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), day.getUTCDate());
  if (local < dayStart) return 0;
  if (local > dayStart) return 24 * 60;
  return part("hour") * 60 + part("minute");
}

/** Meetings at the same time share the width: each with its lane and how many lanes its group needs. */
export function lanes<T extends { start: number; end: number }>(items: T[]): (T & { lane: number; of: number })[] {
  const out: (T & { lane: number; of: number })[] = [];
  let group: (T & { lane: number; of: number })[] = [];
  let until = -1;
  const close = () => { const of = Math.max(1, ...group.map((g) => g.lane + 1)); for (const g of group) g.of = of; out.push(...group); group = []; };
  for (const item of [...items].sort((a, b) => a.start - b.start || b.end - a.end)) {
    if (item.start >= until) close();
    const taken = new Set(group.filter((g) => g.end > item.start).map((g) => g.lane));
    let lane = 0;
    while (taken.has(lane)) lane++;
    group.push({ ...item, lane, of: 1 });
    until = Math.max(until, item.end);
  }
  close();
  return out;
}

/** An event of someone else's calendar on the grid (T-958): whose it is, and the colour that calendar has. */
export interface OtherBlock { key: string; userId: string; owner: string; tone: string; title: string; startAt: string; endAt: string; allDay?: boolean }

/** The present minute, read again every half a minute. */
function useNow(): Date {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => { const timer = window.setInterval(() => setNow(new Date()), 30_000); return () => window.clearInterval(timer); }, []);
  return now;
}

/**
 * The days shown on a time grid, one column a day (T-562, T-957; Microsoft Support "Customize your calendar in Microsoft Teams", read
 * 2026-12-15): "Select Time scale"; "Increase the time scale to see more of your schedule at once, but with fewer details"; "Decrease the
 * time scale to see your schedule close-up, with more details." Each row is one step of the scale; it opens at 08:00, or an hour before
 * now when today is shown.
 */
export function DayTimeline({ meetingsOn, othersOn, onOther, name, days, today, timeZone, scale, head, canMove, onMove, onOpen, onNew }: {
  meetingsOn: (day: Date) => Meeting[];
  /** Other people's events of the day, among mine (T-958), and what choosing one does. */
  othersOn?: (day: Date) => OtherBlock[];
  onOther?: (block: OtherBlock) => void;
  /** Whose calendar this grid is, when several stand side by side. */
  name?: string; days: Date[]; today?: Date; timeZone: string; scale: TimeScale;
  /** The days' headings, one for each column. */
  head?: ReactNode;
  /**
   * Rescheduling by dragging (T-796; Microsoft Support "Schedule a meeting in Microsoft Teams", read 2026-12-20: "To quickly update a
   * meeting time, select a meeting in your Teams calendar, drag it into a new timeslot, and drop it."): which meetings may be moved, and
   * where one was dropped: its day and the minutes since that day's midnight, on a step of the scale.
   */
  canMove?: (meeting: Meeting) => boolean;
  onMove?: (meeting: Meeting, startMinute: number, day: Date) => void;
  onOpen?: (meeting: Meeting, day: Date) => void;
  /** An empty time was chosen: a new meeting there. */
  onNew?: (day: Date, startMinute: number) => void;
}) {
  const { t, i18n } = useTranslation();
  const box = useRef<HTMLDivElement>(null);
  const grid = useRef<HTMLDivElement>(null);
  // The meeting being dragged and how far below its top it was grabbed.
  const grab = useRef<{ meeting: Meeting; offset: number } | null>(null);
  const now = useNow();
  const px = ROW_PX / scale;
  const showsToday = today !== undefined && days.some((day) => day.getTime() === today.getTime());
  const nowMinute = today ? minutesInto(now, today, timeZone) : 0;
  const first = useRef(0);
  first.current = showsToday ? Math.max(0, nowMinute - 60) : 8 * 60;
  useEffect(() => { if (box.current) box.current.scrollTop = first.current * px; }, [px, showsToday]);
  const label = dateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone: "UTC" });
  const at = (minute: number) => label.format(new Date(Date.UTC(2000, 0, 1, 0, minute)));
  const rows = Array.from({ length: (24 * 60) / scale }, (_, index) => index * scale);
  const columns = { gridTemplateColumns: `repeat(${days.length}, minmax(0, 1fr))` };
  // The day and minute under the pointer.
  const place = (target: EventTarget, clientY: number) => {
    const day = days[Number((target as Element).closest<HTMLElement>("[data-day]")?.dataset.day ?? 0)];
    return day && grid.current ? { day, minute: (clientY - grid.current.getBoundingClientRect().top) / px } : null;
  };
  // Whole days (T-1008) stand above the hours, in their own row.
  const whole = days.map((day) => ({ day, mine: meetingsOn(day).filter((m) => m.allDay), others: (othersOn?.(day) ?? []).filter((o) => o.allDay) }));
  const hasWhole = whole.some((entry) => entry.mine.length + entry.others.length > 0);
  return <div ref={box} className="bc-calendar-timeline" role="region" aria-label={name ? t("calendar.timelineOf", { name }) : t("calendar.timeline")} tabIndex={0}>
    {(head || hasWhole) && <div className="bc-calendar-timeline-top">
      {head && <div className="bc-calendar-timeline-head" role="group" aria-label={t("calendar.chooseDay")} style={columns}>{head}</div>}
      {hasWhole && <div className="bc-calendar-timeline-whole" role="group" aria-label={t("calendar.allDay")}>
        <span aria-hidden="true">{t("calendar.allDay")}</span>
        <div style={columns}>{whole.map(({ day, mine, others }) => <div key={day.toISOString()}>
          {mine.map((m) => <button key={`${m.id}|${m.occurrenceStart ?? ""}`} type="button" title={m.title} data-category={m.myCategories?.[0]}
            className={m.myCategories?.length ? `bc-cat-${m.myCategories[0]}` : undefined} disabled={!onOpen} onClick={() => onOpen?.(m, day)}>{m.title}</button>)}
          {others.map((other) => <button key={other.key} type="button" title={`${other.title}, ${other.owner}`} data-category={other.tone} className={`is-other bc-cat-${other.tone}`}
            onClick={() => onOther?.(other)}>{other.title}{!name && ` · ${other.owner}`}</button>)}
        </div>)}</div>
      </div>}
    </div>}
    <div ref={grid} className="bc-calendar-timeline-grid" style={{ height: 24 * 60 * px }}
      onDragOver={(event) => { if (grab.current) { event.preventDefault(); if (event.dataTransfer) event.dataTransfer.dropEffect = "move"; } }}
      onDrop={(event) => {
        const held = grab.current;
        grab.current = null;
        const spot = held && onMove ? place(event.target, event.clientY - held.offset) : null;
        if (!held || !spot) return;
        event.preventDefault();
        onMove!(held.meeting, Math.min(24 * 60 - scale, Math.max(0, Math.round(spot.minute / scale) * scale)), spot.day);
      }}>
      {rows.map((minute) => <div key={minute} className={minute % 60 === 0 ? "bc-calendar-timeline-row is-hour" : "bc-calendar-timeline-row"} style={{ top: minute * px, height: ROW_PX }}>
        {minute % 60 === 0 && <span>{at(minute)}</span>}
      </div>)}
      <div className="bc-calendar-timeline-days" style={columns}>
        {days.map((day, index) => <div key={day.toISOString()} data-day={index} className={showsToday && day.getTime() === today!.getTime() ? "is-today" : undefined}
          onClick={onNew ? (event) => {
            if (event.target !== event.currentTarget) return;
            const spot = place(event.target, event.clientY);
            if (spot) onNew(spot.day, Math.min(24 * 60 - scale, Math.max(0, Math.floor(spot.minute / Math.max(scale, 30)) * Math.max(scale, 30))));
          } : undefined}>
          {showsToday && day.getTime() === today!.getTime() && <i className="bc-calendar-timeline-now" aria-hidden="true" style={{ top: nowMinute * px }} />}
          {lanes([...meetingsOn(day).filter((m) => !m.allDay).map((m) => ({ m, other: null })), ...(othersOn?.(day) ?? []).filter((o) => !o.allDay).map((other) => ({ m: null, other }))].map((item) => {
            const event = item.m ?? item.other!;
            const start = minutesInto(new Date(event.startAt), day, timeZone);
            return { ...item, start, end: Math.max(start + scale / 2, minutesInto(new Date(event.endAt), day, timeZone)) };
          })).map(({ m, other, start, end, lane, of }) => {
            const height = Math.max(ROW_PX * 0.75, (end - start) * px);
            const time = `${at(start)} – ${at(Math.min(end, 24 * 60 - 1))}`;
            const place = { top: start * px, height, insetInlineStart: `${(lane / of) * 100}%`, inlineSize: `calc(${100 / of}% - 3px)` };
            if (!m) {
              return <button key={other!.key} type="button" data-category={other!.tone} className={`bc-calendar-timeline-event is-other bc-cat-${other!.tone}`} style={place}
                title={`${other!.title}, ${other!.owner}, ${time}`} aria-label={`${other!.title}, ${other!.owner}, ${time}`} onClick={() => onOther?.(other!)}>
                <b>{other!.title}</b>{height >= ROW_PX * 1.6 && <small>{name ? time : other!.owner}</small>}</button>;
            }
            const movable = !!onMove && canMove?.(m) === true;
            return <div key={`${m.id}|${m.occurrenceStart ?? ""}`} data-category={m.myCategories?.[0]}
              className={["bc-calendar-timeline-event", movable ? "is-movable" : "", m.myCategories?.length ? `bc-cat-${m.myCategories[0]}` : ""].join(" ").replace(/\s+/g, " ").trim()}
              style={place}
              role={onOpen ? "button" : undefined} tabIndex={onOpen ? 0 : undefined} aria-label={onOpen ? `${m.title}, ${time}` : undefined}
              onClick={onOpen ? () => onOpen(m, day) : undefined}
              onKeyDown={onOpen ? (event) => { if (event.key === "Enter" || event.key === " ") { event.preventDefault(); onOpen(m, day); } } : undefined}
              draggable={movable || undefined} title={movable ? `${m.title}, ${time} · ${t("calendar.dragToMove")}` : `${m.title}, ${time}`}
              onDragStart={movable ? (event) => {
                grab.current = { meeting: m, offset: event.clientY - event.currentTarget.getBoundingClientRect().top };
                if (event.dataTransfer) { event.dataTransfer.effectAllowed = "move"; event.dataTransfer.setData("text/plain", m.title); }
              } : undefined}
              onDragEnd={movable ? () => { grab.current = null; } : undefined}><b>{m.title}</b>{height >= ROW_PX * 1.6 && <small>{time}</small>}</div>;
          })}
        </div>)}
      </div>
    </div>
  </div>;
}
