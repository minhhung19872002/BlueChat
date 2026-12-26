import { notification } from "antd";
import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { dateFormat } from "../format";
import { MeetingResponse, meetingsApi, type Meeting } from "../api/meetings";
import { inDesktopApp, notifyHost } from "../desktop/bridge";
import { useActiveCall } from "../media/activeCall";
import { useSession } from "../store/session";
import { notifySound } from "./notifySound";

/** How long before a meeting starts it is announced, and how often the calendar is looked at (T-350). */
export const ALERT_BEFORE_MS = 5 * 60_000;
export const CHECK_EVERY_MS = 60_000;

/** Meetings to announce now: starting within the next five minutes (or just started), not cancelled, not declined, not already told. */
export function dueMeetings(meetings: Meeting[], now: number, told: ReadonlySet<string>): Meeting[] {
  return meetings.filter((meeting) => {
    const start = new Date(meeting.startAt).getTime();
    // Whole days (T-1008) begin at midnight, which is not when anyone joins.
    return !meeting.cancelled && !meeting.allDay && meeting.myResponse !== MeetingResponse.Declined && meeting.myShowAs !== 1
      && start - now <= ALERT_BEFORE_MS && now - start < 60_000 && !told.has(`${meeting.id}:${meeting.startAt}`);
  });
}

/**
 * A meeting about to start (T-350): while BlueChat is open, a notice five minutes before with "Join", like a calendar reminder. Not for
 * meetings I declined or show as free, nor for the one whose call I am already in. Each occurrence is told once per browser session.
 */
export function MeetingStartAlerts() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  // Meeting start notifications have their own sound setting (T-571).
  const sound = useSession((state) => state.settings.callSounds ?? true);
  const chime = useSession((state) => state.settings.notificationSounds?.meetings);
  const told = useRef(new Set<string>(JSON.parse(sessionStorage.getItem("bc.meetingAlerts") ?? "[]") as string[]));
  // The meeting told last (T-434; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Join from meeting started
  // toast." Ctrl+Shift+J, "Open meeting chat from meeting notification." Ctrl+Shift+R, desktop app only — the web app has "No shortcut"
  // and a browser keeps both keys): for ten minutes after its notice.
  const latest = useRef<{ key: string; join: string; chat: string | null; until: number } | null>(null);
  // The notice of a meeting joined another way goes: it stayed over the call's own buttons (BUG-229).
  const shown = useRef(new Map<string, string>());
  const inCall = useActiveCall((state) => state.conversationId);
  useEffect(() => {
    const key = inCall && shown.current.get(inCall);
    if (!key) return;
    notification.destroy(key);
    shown.current.delete(inCall);
  }, [inCall]);
  useEffect(() => {
    if (!inDesktopApp()) return;
    const onKey = (event: KeyboardEvent) => {
      const told = latest.current;
      if (!told || Date.now() > told.until || !event.ctrlKey || !event.shiftKey || event.altKey || event.metaKey) return;
      const path = event.code === "KeyJ" ? told.join : event.code === "KeyR" ? told.chat : null;
      if (!path) return;
      event.preventDefault();
      notification.destroy(told.key);
      latest.current = null;
      navigate(path);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [navigate]);
  useEffect(() => {
    let live = true;
    const check = async () => {
      const now = Date.now();
      const meetings = await meetingsApi.list(new Date(now - 60_000), new Date(now + ALERT_BEFORE_MS + CHECK_EVERY_MS)).catch(() => [] as Meeting[]);
      if (!live) return;
      for (const meeting of dueMeetings(meetings, Date.now(), told.current)) {
        const key = `${meeting.id}:${meeting.startAt}`;
        told.current.add(key);
        sessionStorage.setItem("bc.meetingAlerts", JSON.stringify([...told.current].slice(-50)));
        if (useActiveCall.getState().conversationId === meeting.conversationId) continue;
        const when = dateFormat(i18n.language, { timeStyle: "short" }).format(new Date(meeting.startAt));
        const description = t("notify.meetingStarting", { time: when });
        const path = `/meet/${meeting.joinCode}`;
        const chat = meeting.conversationId ? `/chat?c=${meeting.conversationId}` : null;
        latest.current = { key, join: path, chat, until: Date.now() + 10 * 60_000 };
        notifyHost(meeting.title, description, path);
        if (inDesktopApp()) continue;
        if (sound) notifySound(chime);
        if (meeting.conversationId) shown.current.set(meeting.conversationId, key);
        notification.open({
          key, message: meeting.title, description, duration: 0,
          actions: <>
            {chat && <button type="button" onClick={() => { notification.destroy(key); navigate(chat); }}>{t("notify.meetingChat")}</button>}
            <button type="button" className="bc-primary" onClick={() => { notification.destroy(key); navigate(path); }}>{t("meeting.join")}</button>
          </>,
        });
      }
    };
    void check();
    const timer = window.setInterval(() => void check(), CHECK_EVERY_MS);
    return () => { live = false; window.clearInterval(timer); };
  }, [chime, i18n.language, navigate, sound, t]);
  return null;
}
