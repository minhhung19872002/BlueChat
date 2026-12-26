import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { MeetingJoinFacts } from "./MeetingJoinInfo";
import "./CalendarWorkspace.css";

/** How long an instant meeting is put in the calendar for; it may run past it like any meeting. */
export const MEET_NOW_MINUTES = 60;

/**
 * "Meet now" from the calendar (T-514; Microsoft Support "Start an instant meeting in Microsoft Teams", read 2026-12-14): edit the meeting
 * name, "Get a link to share" (then the meeting options can be changed), and "Start meeting" opens the pre-join screen. The meeting is made
 * once, starting now, with nobody invited: people join by the link, its chat and notes stay afterwards.
 */
export function MeetNowDialog({ timeZone, onClose, onCreated, onOptions, onStart }: {
  timeZone: string; onClose: () => void; onCreated: (meeting: Meeting) => void; onOptions: (meeting: Meeting) => void; onStart: (meeting: Meeting) => void;
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(() => t("meeting.meetNowName"));
  const [meeting, setMeeting] = useState<Meeting | null>(null);
  const [joining, setJoining] = useState<{ passcode: string; link: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const making = useRef<Promise<Meeting> | null>(null);

  const ensure = (): Promise<Meeting> => {
    if (meeting) return Promise.resolve(meeting);
    making.current ??= (() => {
      const start = new Date();
      return meetingsApi.create({
        title: name.trim() || t("meeting.meetNowName"), descriptionHtml: null, startAt: start.toISOString(),
        endAt: new Date(start.getTime() + MEET_NOW_MINUTES * 60_000).toISOString(), timeZone, recurrence: null, invitees: [], instant: true,
      }).then((created) => { setMeeting(created.meeting); setJoining(created); onCreated(created.meeting); return created.meeting; })
        .catch((failure: unknown) => { making.current = null; throw failure; });
    })();
    return making.current;
  };
  const run = (then: (made: Meeting) => void) => {
    setError(null);
    void ensure().then(then).catch((failure: unknown) => setError(failure instanceof Error ? failure.message : t("meeting.failed")));
  };

  return <div className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.meetNow")}>
    <h2>{t("meeting.meetNow")}</h2>
    <label>{t("meeting.meetNowNameLabel")}<input value={name} maxLength={256} disabled={meeting !== null} onChange={(e) => setName(e.target.value)} /></label>
    {meeting && joining && <MeetingJoinFacts meetingId={meeting.id} joinCode={meeting.joinCode} passcode={joining.passcode} link={joining.link} />}
    {error && <p role="alert">{error}</p>}
    <div className="bc-meeting-actions">
      <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
      {!meeting && <button type="button" onClick={() => run(() => undefined)}>{t("meeting.getLink")}</button>}
      {meeting && <button type="button" onClick={() => onOptions(meeting)}>{t("meeting.configureOptions")}</button>}
      <button type="button" className="bc-primary" onClick={() => run(onStart)}>{t("meeting.startMeeting")}</button>
    </div>
  </div>;
}
