import { notification } from "antd";
import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { MeetingResponse, meetingsApi, type Meeting } from "../api/meetings";
import { dateFormat } from "../format";
import { inDesktopApp, notifyHost } from "../desktop/bridge";
import { useActiveCall } from "../media/activeCall";
import { spanText } from "../modules/calendar/wholeDays";
import { useSession } from "../store/session";
import { notifySound } from "./notifySound";
import { DEFAULT_REMINDER } from "./reminderTimes";

const CHECK_EVERY_MS = 60_000;
/** The calendar is read this often; a meeting that is due is looked at again before anyone is told. */
const READ_EVERY_MS = 10 * 60_000;
const FURTHEST_MS = 10080 * 60_000;
const KEPT = "bc.meetingReminders";

/** The meetings to be reminded of now: their time has come and they have not started. Whole days (T-1008) begin at midnight, so only when asked. */
export function dueReminders(meetings: Meeting[], now: number, usual: number, told: ReadonlySet<string>): Meeting[] {
  return meetings.filter((m) => {
    const minutes = m.myReminder ?? (m.allDay ? -1 : usual);
    const start = new Date(m.startAt).getTime();
    return minutes >= 0 && !m.cancelled && m.myResponse !== MeetingResponse.Declined && start > now && start - now <= minutes * 60_000 && !told.has(keyOf(m));
  });
}

const keyOf = (m: Meeting) => `${m.id}:${m.startAt}`;

// Kept on this device, not for a browser session as the notice at the start: a reminder may come a week before.
function toldBefore(): string[] {
  try { return JSON.parse(localStorage.getItem(KEPT) ?? "[]") as string[]; } catch { return []; }
}

/** Reminds me of a meeting ahead of it (T-1005), at my usual time or the one I chose for it, while BlueChat is open. */
export function MeetingReminders() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const usual = useSession((state) => state.settings.meetingReminder ?? DEFAULT_REMINDER);
  const timeZone = useSession((state) => state.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const sound = useSession((state) => state.settings.callSounds ?? true);
  const chime = useSession((state) => state.settings.notificationSounds?.meetings);
  // Someone in the meeting needs no reminder of it, and on a phone it lay over the call's menu (BUG-364).
  const shown = useRef(new Map<string, string>());
  const inCall = useActiveCall((state) => state.conversationId);
  useEffect(() => {
    const key = inCall && shown.current.get(inCall);
    if (!key) return;
    notification.destroy(key);
    shown.current.delete(inCall);
  }, [inCall]);
  useEffect(() => {
    let live = true;
    let meetings: Meeting[] = [];
    let readAt = -Infinity;
    const read = async () => {
      const now = Date.now();
      const found = await meetingsApi.list(new Date(now), new Date(now + FURTHEST_MS + READ_EVERY_MS)).catch(() => null);
      if (found) { meetings = found; readAt = now; }
      return found !== null;
    };
    const due = () => dueReminders(meetings, Date.now(), usual, new Set(toldBefore()));
    const check = async () => {
      const fresh = Date.now() - readAt >= READ_EVERY_MS && await read();
      if (!live || due().length === 0) return;
      // It may have been moved or cancelled since.
      if (!fresh && !await read()) return;
      if (!live) return;
      for (const m of due()) {
        const key = keyOf(m);
        try { localStorage.setItem(KEPT, JSON.stringify([...toldBefore(), key].slice(-200))); } catch { /* told again after a reload */ }
        if (m.conversationId && useActiveCall.getState().conversationId === m.conversationId) continue;
        const description = m.allDay ? spanText({ ...m, endAt: m.endAt }, timeZone, i18n.language, t)
          : t("notify.meetingReminder", { time: dateFormat(i18n.language, { timeZone, weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }).format(new Date(m.startAt)) });
        notifyHost(m.title, description, "/calendar");
        if (inDesktopApp()) continue;
        if (sound) notifySound(chime);
        if (m.conversationId) shown.current.set(m.conversationId, `reminder:${key}`);
        notification.open({ key: `reminder:${key}`, message: m.title, description, duration: 0,
          actions: <button type="button" onClick={() => { notification.destroy(`reminder:${key}`); navigate("/calendar"); }}>{t("notify.openCalendar")}</button> });
      }
    };
    void check();
    const timer = window.setInterval(() => void check(), CHECK_EVERY_MS);
    return () => { live = false; window.clearInterval(timer); };
  }, [chime, i18n.language, navigate, sound, t, timeZone, usual]);
  return null;
}
