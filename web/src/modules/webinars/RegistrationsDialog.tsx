import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { RegistrationStatus, webinarLink, webinarsApi } from "../../api/webinars";
import { callDuration } from "../../media/duration";
import "./WebinarPage.css";
import "../calendar/CalendarWorkspace.css";
import { questionLabel } from "./RegistrationQuestions";

const STATUS_KEY: Record<number, string> = {
  [RegistrationStatus.Registered]: "webinar.statusRegistered",
  [RegistrationStatus.Pending]: "webinar.statusPending",
  [RegistrationStatus.Waitlisted]: "webinar.statusWaitlisted",
  [RegistrationStatus.Rejected]: "webinar.statusRejected",
  [RegistrationStatus.Cancelled]: "webinar.statusCancelled",
};

/**
 * A webinar's registrations, the organiser's (T-185, T-188): the link to share, registration open or closed, who
 * registered with their answers, approving or turning down those waiting, cancelling a seat, and the list as CSV.
 */
export function RegistrationsDialog({ meeting, onClose }: { meeting: Meeting; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const settings = useQuery({ queryKey: ["webinar-settings", meeting.id], queryFn: () => webinarsApi.settings(meeting.id) });
  const list = useQuery({ queryKey: ["webinar-registrations", meeting.id], queryFn: () => webinarsApi.registrations(meeting.id) });
  const [error, setError] = useState<string | null>(null);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const questions = settings.data?.questions ?? [];
  const seated = (list.data ?? []).filter((r) => r.status === RegistrationStatus.Registered).length;
  const fail = (e: unknown) => setError(e instanceof Error && e.message ? e.message : t("error.generic"));

  const answer = (id: string, status: number) => {
    setError(null);
    void webinarsApi.answer(meeting.id, id, status)
      .then(() => queryClient.invalidateQueries({ queryKey: ["webinar-registrations", meeting.id] })).catch(fail);
  };
  // A registration end time (T-649): "registration is open until the event ends unless the organizer enables and sets a different
  // registration end time". Shown and typed in local time.
  const [endDraft, setEndDraft] = useState<string | null>(null);
  const savedEnd = settings.data?.registrationEndsAt ?? null;
  const endValue = endDraft ?? (savedEnd ? localInput(new Date(savedEnd)) : "");
  const saveEnd = (value: string | null) => {
    if (!settings.data) return;
    setError(null);
    void webinarsApi.saveSettings(meeting.id, { ...settings.data, registrationEndsAt: value ? new Date(value).toISOString() : null })
      .then((saved) => { queryClient.setQueryData(["webinar-settings", meeting.id], saved); setEndDraft(null); }).catch(fail);
  };
  const toggleOpen = () => {
    if (!settings.data) return;
    void webinarsApi.saveSettings(meeting.id, { ...settings.data, registrationOpen: !settings.data.registrationOpen })
      .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
  };
  const download = async () => {
    setError(null);
    try {
      const url = URL.createObjectURL(await webinarsApi.exportCsv(meeting.id));
      const link = document.createElement("a");
      link.href = url;
      link.download = "registrations.csv";
      link.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      fail(e);
    }
  };

  return (
    <div className="bc-meeting-dialog bc-attendance bc-webinar-registrations" role="dialog" aria-label={t("webinar.registrationsOf", { title: meeting.title })}>
      <h2>{t("webinar.registrationsOf", { title: meeting.title })}</h2>
      <label>{t("webinar.link")}<input readOnly value={webinarLink(meeting.joinCode)} onFocus={(e) => e.target.select()} /></label>
      {settings.data && <p className="bc-meeting-hint">
        {settings.data.capacity === null ? t("webinar.seatedCount", { count: seated }) : t("webinar.seatedOf", { count: seated, capacity: settings.data.capacity })}
        {" · "}{t(settings.data.registrationOpen ? "webinar.open" : "webinar.closedShort")}
        {settings.data.registrationOpen && savedEnd && <>{" · "}{t("webinar.closesAt", { time: when.format(new Date(savedEnd)) })}</>}
      </p>}
      {settings.data && <fieldset className="bc-webinar-settings">
        <label><input type="checkbox" checked={savedEnd !== null || endDraft !== null}
          onChange={(e) => { if (e.target.checked) setEndDraft(localInput(new Date(Math.min(Date.now() + 86_400_000, new Date(meeting.startAt).getTime())))); else { setEndDraft(null); if (savedEnd) saveEnd(null); } }} />
          {t("webinar.registrationEnd")}</label>
        {(savedEnd !== null || endDraft !== null) && <>
          <input type="datetime-local" aria-label={t("webinar.registrationEndTime")} value={endValue} max={localInput(new Date(meeting.endAt))}
            onChange={(e) => setEndDraft(e.target.value)} />
          <button type="button" disabled={!endValue || endDraft === null} onClick={() => saveEnd(endValue)}>{t("webinar.saveEnd")}</button>
        </>}
      </fieldset>}
      {list.data?.length === 0 && <p>{t("webinar.noRegistrations")}</p>}
      {list.data && list.data.length > 0 && <table>
        <thead><tr>
          <th scope="col">{t("attendance.name")}</th><th scope="col">{t("webinar.email")}</th><th scope="col">{t("webinar.status")}</th>
          <th scope="col">{t("webinar.registeredAt")}</th><th scope="col">{t("webinar.attended")}</th>
          {questions.map((q) => <th key={q.id} scope="col">{questionLabel(t, q)}</th>)}
          <th scope="col"><span className="bc-visually-hidden">{t("webinar.actions")}</span></th>
        </tr></thead>
        <tbody>
          {list.data.map((r) => <tr key={r.id}>
            <th scope="row">{r.name}</th>
            <td>{r.email}</td>
            <td>{t(STATUS_KEY[r.status] ?? "webinar.statusRegistered")}</td>
            <td>{when.format(new Date(r.registeredAt))}</td>
            <td>{r.attendedSeconds === null || r.attendedSeconds === undefined ? t("webinar.didNotAttend") : callDuration(r.attendedSeconds)}</td>
            {questions.map((q) => <td key={q.id}>{r.answers[q.id] ?? ""}</td>)}
            <td>
              {(r.status === RegistrationStatus.Pending || r.status === RegistrationStatus.Waitlisted) && <>
                <button type="button" onClick={() => answer(r.id, RegistrationStatus.Registered)}>{t("webinar.approve", { name: r.name })}</button>
                <button type="button" onClick={() => answer(r.id, RegistrationStatus.Rejected)}>{t("webinar.reject", { name: r.name })}</button>
              </>}
              {r.status === RegistrationStatus.Registered && <button type="button" onClick={() => answer(r.id, RegistrationStatus.Cancelled)}>
                {t("webinar.cancelSeat", { name: r.name })}</button>}
            </td>
          </tr>)}
        </tbody>
      </table>}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" disabled={!settings.data} onClick={toggleOpen}>{t(settings.data?.registrationOpen === false ? "webinar.reopen" : "webinar.close")}</button>
        <button type="button" disabled={!list.data || list.data.length === 0} onClick={() => void download()}>{t("attendance.download")}</button>
        <button type="button" className="bc-primary" onClick={onClose}>{t("call.dismiss")}</button>
      </div>
    </div>
  );
}

/** A time as a datetime-local input shows it, in local time. */
function localInput(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}
