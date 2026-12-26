import { useEffect, useState } from "react";
import { meetingsApi } from "../api/meetings";

/** How long before a meeting's scheduled end people in it are told (T-352). */
export const END_WARNING_MS = 5 * 60_000;

/**
 * The scheduled end of the meeting occurrence going on now (T-352), and whether to say it ends soon: from five minutes before its end until
 * it ends, once (dismissed stays dismissed). A meeting without a schedule (Meet now's own calls) gives nothing.
 */
export function useMeetingEnd(meetingId: string | null, now: () => number = Date.now) {
  const [endAt, setEndAt] = useState<number | null>(null);
  const [tick, setTick] = useState(0);
  const [dismissed, setDismissed] = useState(false);
  useEffect(() => {
    setEndAt(null);
    if (!meetingId) return;
    let live = true;
    const at = now();
    // The occurrence going on now: a series' own start and end are its first occurrence's.
    void meetingsApi.list(new Date(at - 24 * 3_600_000), new Date(at + 24 * 3_600_000)).then((meetings) => {
      const current = meetings.filter((m) => m.id === meetingId && !m.cancelled && !m.allDay && new Date(m.startAt).getTime() <= at + END_WARNING_MS
        && new Date(m.endAt).getTime() > at).sort((a, b) => a.startAt.localeCompare(b.startAt))[0];
      if (live && current) setEndAt(new Date(current.endAt).getTime());
    }).catch(() => undefined);
    return () => { live = false; };
  }, [meetingId, now]);
  useEffect(() => {
    if (endAt === null) return;
    const timer = window.setInterval(() => setTick((value) => value + 1), 15_000);
    return () => window.clearInterval(timer);
  }, [endAt]);
  void tick;
  const left = endAt === null ? null : endAt - now();
  const minutes = left === null ? 0 : Math.max(1, Math.ceil(left / 60_000));
  return { shown: !dismissed && left !== null && left > 0 && left <= END_WARNING_MS, minutes, dismiss: () => setDismissed(true) };
}
