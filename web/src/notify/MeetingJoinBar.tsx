import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { MeetingResponse, meetingsApi, type Meeting } from "../api/meetings";
import { useActiveCall } from "../media/activeCall";
import { onEvent } from "../realtime/gateway";
import { CHECK_EVERY_MS } from "./MeetingStartAlerts";

/** "Show meeting join bar" (T-687), a choice kept on this device; on unless turned off. */
export const JOIN_BAR_KEY = "bc.meetingJoinBar";
export const joinBarShown = () => localStorage.getItem(JOIN_BAR_KEY) !== "off";

/** Meetings going on now that I may join: started, not ended, not cancelled, not declined, not shown as free. */
export function meetingsInProgress(meetings: Meeting[], now: number): Meeting[] {
  return meetings.filter((meeting) => !meeting.cancelled && !meeting.allDay && meeting.myResponse !== MeetingResponse.Declined && meeting.myShowAs !== 1
    && new Date(meeting.startAt).getTime() <= now && now < new Date(meeting.endAt).getTime());
}

/**
 * The meeting join bar (T-687; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15: Settings > Notifications and
 * activity > Meetings, "Choose to Show meeting join bar."): in the top bar while a meeting of mine is going on and I am not in its call,
 * its title with "Join"; closing it hides that occurrence for this browser session.
 */
export function MeetingJoinBar() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const inCall = useActiveCall((state) => state.conversationId);
  const [meetings, setMeetings] = useState<Meeting[]>([]);
  const [closed, setClosed] = useState<string[]>(() => JSON.parse(sessionStorage.getItem("bc.joinBarClosed") ?? "[]") as string[]);
  useEffect(() => {
    let live = true;
    const check = () => {
      const now = Date.now();
      void meetingsApi.list(new Date(now - 24 * 3_600_000), new Date(now + CHECK_EVERY_MS))
        .then((found) => { if (live) setMeetings(meetingsInProgress(found, Date.now())); }).catch(() => undefined);
    };
    check();
    const timer = window.setInterval(check, CHECK_EVERY_MS);
    // A meeting that was called off, moved, or whose call ended goes at once (BUG-212).
    const stop = onEvent((event) => { if (event.type === "meeting.changed" || event.type === "call.ended") check(); });
    return () => { live = false; window.clearInterval(timer); stop(); };
  }, []);
  const key = (meeting: Meeting) => `${meeting.id}:${meeting.startAt}`;
  const meeting = meetings.find((item) => item.conversationId !== inCall && !closed.includes(key(item)));
  if (!meeting) return null;
  const close = () => {
    const next = [...closed, key(meeting)].slice(-50);
    setClosed(next);
    sessionStorage.setItem("bc.joinBarClosed", JSON.stringify(next));
  };
  return <div className="bc-join-bar" role="status" aria-label={t("notify.joinBar")}>
    <span className="bc-join-bar-title">{t("notify.joinBarNow", { title: meeting.title })}</span>
    <button type="button" className="bc-primary" onClick={() => navigate(`/meet/${meeting.joinCode}`)}>{t("meeting.join")}</button>
    <button type="button" aria-label={t("notify.joinBarClose", { title: meeting.title })} onClick={close}>×</button>
  </div>;
}
