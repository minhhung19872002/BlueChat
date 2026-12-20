import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";

/** Minutes a timeline row stands for (T-562); 30 by default. */
export const TIME_SCALES = [60, 30, 15, 10, 5] as const;
export type TimeScale = (typeof TIME_SCALES)[number];

const ROW_PX = 24;

/** Minutes since local midnight of <paramref name="day"/> in the time zone, clamped to the day. */
function minutesInto(instant: Date, day: Date, timeZone: string): number {
  const parts = new Intl.DateTimeFormat("en-CA", { timeZone, year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hourCycle: "h23" })
    .formatToParts(instant);
  const part = (type: string) => Number(parts.find((p) => p.type === type)?.value ?? 0);
  const local = Date.UTC(part("year"), part("month") - 1, part("day"));
  const dayStart = Date.UTC(day.getUTCFullYear(), day.getUTCMonth(), day.getUTCDate());
  if (local < dayStart) return 0;
  if (local > dayStart) return 24 * 60;
  return part("hour") * 60 + part("minute");
}

/**
 * The selected day on a time grid (T-562; Microsoft Support "Customize your calendar in Microsoft Teams", read 2026-12-15): "Select Time
 * scale"; "Increase the time scale to see more of your schedule at once, but with fewer details"; "Decrease the time scale to see your
 * schedule close-up, with more details." Each row is one step of the scale; it opens at 08:00.
 */
export function DayTimeline({ meetings, day, timeZone, scale, canMove, onMove }: {
  meetings: Meeting[]; day: Date; timeZone: string; scale: TimeScale;
  /**
   * Rescheduling by dragging (T-796; Microsoft Support "Schedule a meeting in Microsoft Teams", read 2026-12-20: "To quickly update a
   * meeting time, select a meeting in your Teams calendar, drag it into a new timeslot, and drop it."): which meetings may be moved, and
   * where one was dropped, in minutes since the day's midnight, on a step of the scale.
   */
  canMove?: (meeting: Meeting) => boolean;
  onMove?: (meeting: Meeting, startMinute: number) => void;
}) {
  const { t, i18n } = useTranslation();
  const box = useRef<HTMLDivElement>(null);
  const grid = useRef<HTMLDivElement>(null);
  // The meeting being dragged and how far below its top it was grabbed.
  const grab = useRef<{ meeting: Meeting; offset: number } | null>(null);
  const px = ROW_PX / scale;
  useEffect(() => { if (box.current) box.current.scrollTop = 8 * 60 * px; }, [px]);
  const label = new Intl.DateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone: "UTC" });
  const rows = Array.from({ length: (24 * 60) / scale }, (_, index) => index * scale);
  return <div ref={box} className="bc-calendar-timeline" role="region" aria-label={t("calendar.timeline")} tabIndex={0}>
    <div ref={grid} className="bc-calendar-timeline-grid" style={{ height: 24 * 60 * px }}
      onDragOver={(event) => { if (grab.current) { event.preventDefault(); if (event.dataTransfer) event.dataTransfer.dropEffect = "move"; } }}
      onDrop={(event) => {
        const held = grab.current;
        grab.current = null;
        if (!held || !grid.current || !onMove) return;
        event.preventDefault();
        const raw = (event.clientY - grid.current.getBoundingClientRect().top - held.offset) / px;
        onMove(held.meeting, Math.min(24 * 60 - scale, Math.max(0, Math.round(raw / scale) * scale)));
      }}>
      {rows.map((minute) => <div key={minute} className={minute % 60 === 0 ? "bc-calendar-timeline-row is-hour" : "bc-calendar-timeline-row"} style={{ top: minute * px, height: ROW_PX }}>
        {(minute % 60 === 0 || scale >= 30) && <span>{label.format(new Date(Date.UTC(2000, 0, 1, 0, minute)))}</span>}
      </div>)}
      {meetings.map((m) => {
        const start = minutesInto(new Date(m.startAt), day, timeZone);
        const end = Math.max(start + scale / 2, minutesInto(new Date(m.endAt), day, timeZone));
        const movable = !!onMove && canMove?.(m) === true;
        return <div key={`${m.id}|${m.occurrenceStart ?? ""}`} data-category={m.myCategories?.[0]}
          className={["bc-calendar-timeline-event", m.cancelled ? "is-cancelled" : "", movable ? "is-movable" : "", m.myCategories?.length ? `bc-cat-${m.myCategories[0]}` : ""].join(" ").replace(/\s+/g, " ").trim()}
          style={{ top: start * px, height: Math.max(ROW_PX * 0.75, (end - start) * px) }}
          draggable={movable || undefined} title={movable ? t("calendar.dragToMove") : undefined}
          onDragStart={movable ? (event) => {
            grab.current = { meeting: m, offset: event.clientY - event.currentTarget.getBoundingClientRect().top };
            if (event.dataTransfer) { event.dataTransfer.effectAllowed = "move"; event.dataTransfer.setData("text/plain", m.title); }
          } : undefined}
          onDragEnd={movable ? () => { grab.current = null; } : undefined}>{m.title}</div>;
      })}
    </div>
  </div>;
}
