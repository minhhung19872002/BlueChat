import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { PersonFace } from "../../presence/PersonPhoto";
import { ApiError } from "../../api/errors";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { callDuration } from "../../media/duration";
import "./CalendarWorkspace.css";

const ROLE_KEY = ["call.organizer", "call.presenter", "call.attendee"] as const;

/**
 * Attendance (T-176), the organiser's: each time the meeting met, who was in, from when to when and for how long, as
 * the media node saw it; and the report as CSV to download.
 */
export function AttendanceDialog({ meeting, onClose }: { meeting: Meeting; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const rooms = useQuery({ queryKey: ["meeting-rooms", meeting.id], queryFn: () => meetingsApi.rooms(meeting.id) });
  const [chosen, setChosen] = useState<string | null>(null);
  const callId = chosen ?? rooms.data?.[0]?.callId ?? null;
  const report = useQuery({ queryKey: ["attendance", callId], queryFn: () => meetingsApi.attendance(callId!), enabled: callId !== null });
  const [error, setError] = useState<string | null>(null);
  const when = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const time = dateFormat(i18n.language, { timeStyle: "short" });
  // A column for breakout rooms when anyone went into one (T-716).
  const breakouts = !!report.data?.people.some((p) => (p.rooms ?? []).length > 0);
  const consented = (report.data?.people ?? []).some((p) => p.recordingConsent !== null && p.recordingConsent !== undefined);

  const download = async () => {
    if (!callId) return;
    setError(null);
    try {
      const { blob, name } = await meetingsApi.attendanceCsv(callId);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = name;
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      setError(t("attendance.downloadFailed"));
    }
  };

  return (
    <div className="bc-meeting-dialog bc-attendance" role="dialog" aria-label={t("attendance.title", { title: meeting.title })}>
      <h2>{t("attendance.title", { title: meeting.title })}</h2>
      {rooms.data?.length === 0 && <p>{t("attendance.none")}</p>}
      {/* Turned off in the meeting's options (T-369), or not mine: the API says why. */}
      {rooms.error instanceof ApiError && <p role="status">{rooms.error.title}</p>}
      {rooms.data && rooms.data.length > 1 && <label>{t("attendance.when")}
        <select value={callId ?? ""} onChange={(e) => setChosen(e.target.value)}>
          {rooms.data.map((r) => <option key={r.callId} value={r.callId}>{when.format(new Date(r.startedAt))} · {t("attendance.people", { count: r.people })}</option>)}
        </select>
      </label>}
      {/* Identities only (T-667): who came, by name and address. */}
      {report.data?.identityOnly && <><p className="bc-meeting-note">{t("attendance.identityOnly")}</p><table>
        <thead><tr><th scope="col">{t("attendance.name")}</th><th scope="col">{t("attendance.email")}</th></tr></thead>
        <tbody>
          {report.data.people.map((p) => <tr key={p.userId}><th scope="row">{p.hidden ? t("attendance.hidden") : <><PersonFace userId={p.userId} name={p.displayName ?? ""} />{p.displayName}</>}</th><td data-label={t("attendance.email")}>{p.email ?? ""}</td></tr>)}
        </tbody>
      </table></>}
      {report.data && !report.data.identityOnly && <table>
        <thead><tr><th scope="col">{t("attendance.name")}</th><th scope="col">{t("attendance.role")}</th><th scope="col">{t("attendance.joined")}</th>
          <th scope="col">{t("attendance.left")}</th><th scope="col">{t("attendance.duration")}</th>
          {breakouts && <th scope="col">{t("attendance.breakoutRooms")}</th>}
          {consented && <th scope="col">{t("attendance.recordingConsent")}</th>}</tr></thead>
        <tbody>
          {report.data.people.map((p) => (
            <tr key={p.userId}>
              <th scope="row">{p.hidden ? t("attendance.hidden") : <><PersonFace userId={p.userId} name={p.displayName ?? ""} />{p.displayName}</>}</th>
              <td data-label={t("attendance.role")}>{p.role === null || p.role === undefined ? "" : t(ROLE_KEY[p.role] ?? "call.attendee")}</td>
              <td data-label={t("attendance.joined")}>{p.firstJoin ? time.format(new Date(p.firstJoin)) : ""}</td>
              <td data-label={t("attendance.left")}>{p.lastLeave ? time.format(new Date(p.lastLeave)) : t("attendance.stillIn")}</td>
              <td data-label={t("attendance.duration")}>{callDuration(p.seconds)}</td>
              {/* T-716: "which breakout room each person has joined, when they entered it, and when they left" */}
              {breakouts && <td data-label={t("attendance.breakoutRooms")}>{(p.rooms ?? []).map((v, i) => <div key={i}>{t("attendance.inRoom", { room: v.room,
                from: time.format(new Date(v.joinedAt)), to: v.leftAt ? time.format(new Date(v.leftAt)) : t("attendance.stillIn") })}</div>)}</td>}
              {/* T-769: "The consent choice for each participant is included in the attendance report." */}
              {consented && <td data-label={t("attendance.recordingConsent")}>{p.recordingConsent === true ? t("attendance.consentYes") : p.recordingConsent === false ? t("attendance.consentNo") : ""}</td>}
            </tr>
          ))}
        </tbody>
      </table>}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" disabled={!report.data || report.data.people.length === 0} onClick={() => void download()}>{t("attendance.download")}</button>
        <button type="button" className="bc-primary" onClick={onClose}>{t("call.dismiss")}</button>
      </div>
    </div>
  );
}
