import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { RegistrationStatus, webinarLink, webinarsApi } from "../../api/webinars";
import { callDuration } from "../../media/duration";
import "./WebinarPage.css";
import "../calendar/CalendarWorkspace.css";
import { questionLabel } from "./RegistrationQuestions";
import { ExternalPresenters } from "./ExternalPresenters";
import { SitePresenters } from "./SitePresenters";
import { WebinarMails } from "./WebinarMails";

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
  const recap = useQuery({ queryKey: ["recap", meeting.id], queryFn: () => meetingsApi.recap(meeting.id) });
  // "Look at how many people registered for your event, viewed the registration page, canceled their registrations" (T-870).
  const insights = useQuery({ queryKey: ["webinar-insights", meeting.id], queryFn: () => webinarsApi.insights(meeting.id) });
  const [error, setError] = useState<string | null>(null);
  const [mailing, setMailing] = useState(false);
  // T-869 (Microsoft Support "Manage event registration in the Microsoft Teams Events app", read 2026-12-21): "Status" narrows the list;
  // "check names or the Name box, then Decline (#) or Approve (#)". One at a time, so each seat is checked as when answered singly.
  const [statusFilter, setStatusFilter] = useState<number | "all">("all");
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [answering, setAnswering] = useState(false);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const questions = settings.data?.questions ?? [];
  const seated = (list.data ?? []).filter((r) => r.status === RegistrationStatus.Registered).length;
  const fail = (e: unknown) => setError(e instanceof Error && e.message ? e.message : t("error.generic"));

  const answerChosen = async (status: number) => {
    setError(null);
    setAnswering(true);
    try {
      for (const id of chosen) await webinarsApi.answer(meeting.id, id, status);
      setChosen(new Set());
    } catch (e) {
      fail(e);
    } finally {
      setAnswering(false);
      void queryClient.invalidateQueries({ queryKey: ["webinar-registrations", meeting.id] });
      void queryClient.invalidateQueries({ queryKey: ["webinar-insights", meeting.id] });
    }
  };
  const waiting = (status: number) => status === RegistrationStatus.Pending || status === RegistrationStatus.Waitlisted;
  const rows = (list.data ?? []).filter((r) => statusFilter === "all" || r.status === statusFilter);
  const choosable = rows.filter((r) => waiting(r.status));
  const toggle = (id: string) => setChosen((current) => {
    const next = new Set(current);
    if (next.has(id)) next.delete(id); else next.add(id);
    return next;
  });
  const answer = (id: string, status: number) => {
    setError(null);
    void webinarsApi.answer(meeting.id, id, status)
      .then(() => queryClient.invalidateQueries({ queryKey: ["webinar-registrations", meeting.id] })).catch(fail);
  };
  // Registration start and end times (T-649, T-650): "Limit when potential attendees can register for the webinar by setting registration start
  // and end times"; without an end time "registration is open until the event ends".
  const savedEnd = settings.data?.registrationEndsAt ?? null;
  const saveTime = (field: "registrationStartsAt" | "registrationEndsAt", value: string | null) => {
    if (!settings.data) return Promise.resolve();
    setError(null);
    return webinarsApi.saveSettings(meeting.id, { ...settings.data, [field]: value ? new Date(value).toISOString() : null })
      .then((saved) => { queryClient.setQueryData(["webinar-settings", meeting.id], saved); }).catch(fail);
  };
  const toggleOpen = () => {
    if (!settings.data) return;
    void webinarsApi.saveSettings(meeting.id, { ...settings.data, registrationOpen: !settings.data.registrationOpen })
      .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
  };
  // T-876: "Select Insights. You can download the data from there." Built here from what the dialog already shows.
  const downloadInsights = () => {
    if (!insights.data) return;
    const data = insights.data;
    const lines = [`${t("webinar.insightMetric")},${t("webinar.insightValue")}`,
      ...INSIGHT_KEYS.map((k) => `${csvCell(t(`webinar.insight.${k}`))},${data[k]}`),
      "", `${t("webinar.insightDate")},${t("webinar.insightSignUps")}`,
      ...(data.daily ?? []).map((d) => `${d.date},${d.registrations}`)];
    const url = URL.createObjectURL(new Blob(["\uFEFF" + lines.join("\r\n") + "\r\n"], { type: "text/csv" }));
    const link = document.createElement("a");
    link.href = url;
    link.download = "insights.csv";
    link.click();
    URL.revokeObjectURL(url);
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
      {/* A draft (T-860): "View draft" opens the page as attendees will see it; "Publish site" makes it discoverable, after asking. */}
      {settings.data && !settings.data.publishedAt && <div className="bc-webinar-draft" role="status">
        <p>{t("webinar.draftNotice")}</p>
        <a href={webinarLink(meeting.joinCode)} target="_blank" rel="noreferrer">{t("webinar.viewDraft")}</a>
        <button type="button" className="bc-primary" onClick={() => {
          if (!window.confirm(t("webinar.publishConfirm", { title: meeting.title }))) return;
          setError(null);
          void webinarsApi.publish(meeting.id).then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
        }}>{t("webinar.publishSite")}</button>
      </div>}
      <label>{t("webinar.link")}<input readOnly value={webinarLink(meeting.joinCode)} onFocus={(e) => e.target.select()} /></label>
      {!meeting.cancelled && <ExternalPresenters meetingId={meeting.id} />}
      {!meeting.cancelled && <SitePresenters meeting={meeting} />}
      {settings.data && <p className="bc-meeting-hint">
        {settings.data.capacity === null ? t("webinar.seatedCount", { count: seated }) : t("webinar.seatedOf", { count: seated, capacity: settings.data.capacity })}
        {" · "}{t(settings.data.registrationOpen ? "webinar.open" : "webinar.closedShort")}
        {settings.data.registrationOpen && savedEnd && <>{" · "}{t("webinar.closesAt", { time: when.format(new Date(savedEnd)) })}</>}
      </p>}
      {settings.data && <fieldset className="bc-webinar-settings">
        <RegistrationTime label={t("webinar.registrationStart")} timeLabel={t("webinar.registrationStartTime")} saveLabel={t("webinar.saveStart")}
          saved={settings.data.registrationStartsAt ?? null} first={new Date()} last={new Date(meeting.endAt)}
          onSave={(value) => saveTime("registrationStartsAt", value)} />
        <RegistrationTime label={t("webinar.registrationEnd")} timeLabel={t("webinar.registrationEndTime")} saveLabel={t("webinar.saveEnd")}
          saved={savedEnd} first={new Date(Math.min(Date.now() + 86_400_000, new Date(meeting.startAt).getTime()))} last={new Date(meeting.endAt)}
          onSave={(value) => saveTime("registrationEndsAt", value)} />
        {/* The recording for registrants (T-654): one of this webinar's ready recordings; they get a mail with their own link. */}
        {(recap.data?.recordings ?? []).some((r) => r.status === 2) && <label>{t("webinar.recordingForRegistrants")}
          <select value={settings.data.recordingId ?? ""} onChange={(e) => {
            if (e.target.value && !window.confirm(t("webinar.recordingConfirm"))) return;
            setError(null);
            void webinarsApi.publishRecording(meeting.id, e.target.value || null)
              .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
          }}>
            <option value="">{t("webinar.recordingNone")}</option>
            {recap.data!.recordings!.filter((r) => r.status === 2).map((r) => <option key={r.id} value={r.id}>
              {when.format(new Date(r.startedAt))} · {callDuration(Math.round(r.durationMs / 1000))}</option>)}
          </select></label>}
        {/* The first reminder mail (T-653): "Set how many hours or days before the event to send the reminder email". */}
        <label>{t("webinar.reminder")}<select value={settings.data.reminderHours ?? 24} onChange={(e) => {
          if (!settings.data) return;
          setError(null);
          void webinarsApi.saveSettings(meeting.id, { ...settings.data, reminderHours: Number(e.target.value) })
            .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
        }}>
          {REMINDER_HOURS.map((h) => <option key={h} value={h}>{h === 1 ? t("webinar.reminderHour") : h === 24 ? t("webinar.reminderDay") : h % 24 === 0 ? t("webinar.reminderDays", { count: h / 24 })
            : t("webinar.reminderHours", { count: h })}</option>)}
        </select></label>
        {/* "Enable attendee emails" (T-659): only before anyone registered; a public webinar's guests need their link by mail. */}
        <label><input type="checkbox" checked={settings.data.attendeeMails !== false}
          disabled={settings.data.public || (list.data?.length ?? 0) > 0 || list.data === undefined} onChange={(e) => {
            if (!settings.data) return;
            setError(null);
            void webinarsApi.saveSettings(meeting.id, { ...settings.data, attendeeMails: e.target.checked })
              .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
          }} />{t("webinar.attendeeMails")}</label>
        {/* T-867: on by default; only stops the event site's own share buttons, not copying the link. */}
        {settings.data.public && <label><input type="checkbox" checked={settings.data.socialSharing !== false} onChange={(e) => {
          if (!settings.data) return;
          setError(null);
          void webinarsApi.saveSettings(meeting.id, { ...settings.data, socialSharing: e.target.checked })
            .then((saved) => queryClient.setQueryData(["webinar-settings", meeting.id], saved)).catch(fail);
        }} />{t("webinar.socialSharing")}</label>}
        {(settings.data.public || (list.data?.length ?? 0) > 0) && <p className="bc-webinar-note">
          {t(settings.data.public ? "webinar.attendeeMailsPublic" : "webinar.attendeeMailsFixed")}</p>}
      </fieldset>}
      {insights.data && <dl className="bc-webinar-insights" aria-label={t("webinar.insights")}>
        {INSIGHT_KEYS.map((k) => <div key={k}><dt>{t(`webinar.insight.${k}`)}</dt><dd>{insights.data[k]}</dd></div>)}
      </dl>}
      {insights.data && (insights.data.daily?.length ?? 0) > 0 && <DailySignUps daily={insights.data.daily!} locale={i18n.language} />}
      {insights.data && <button type="button" onClick={downloadInsights}>{t("webinar.downloadInsights")}</button>}
      {list.data?.length === 0 && <p>{t("webinar.noRegistrations")}</p>}
      {list.data && list.data.length > 0 && <div className="bc-webinar-bulk">
        <label>{t("webinar.status")}<select value={String(statusFilter)} onChange={(e) => {
          setStatusFilter(e.target.value === "all" ? "all" : Number(e.target.value));
          setChosen(new Set());
        }}>
          <option value="all">{t("webinar.statusAll")}</option>
          {[RegistrationStatus.Pending, RegistrationStatus.Waitlisted, RegistrationStatus.Registered, RegistrationStatus.Rejected, RegistrationStatus.Cancelled]
            .map((s) => <option key={s} value={s}>{t(STATUS_KEY[s] ?? "webinar.statusRegistered")}</option>)}
        </select></label>
        {chosen.size > 0 && <>
          <button type="button" disabled={answering} onClick={() => void answerChosen(RegistrationStatus.Registered)}>
            {t("webinar.approveChosen", { count: chosen.size })}</button>
          <button type="button" disabled={answering} onClick={() => void answerChosen(RegistrationStatus.Rejected)}>
            {t("webinar.declineChosen", { count: chosen.size })}</button>
        </>}
      </div>}
      {list.data && list.data.length > 0 && <table>
        <thead><tr>
          <th scope="col">{choosable.length > 0 && <input type="checkbox" aria-label={t("webinar.chooseAll")}
            checked={choosable.every((r) => chosen.has(r.id))}
            onChange={(e) => setChosen(e.target.checked ? new Set(choosable.map((r) => r.id)) : new Set())} />}</th>
          <th scope="col">{t("attendance.name")}</th><th scope="col">{t("webinar.email")}</th><th scope="col">{t("webinar.status")}</th>
          <th scope="col">{t("webinar.registeredAt")}</th><th scope="col">{t("webinar.attended")}</th>
          {questions.map((q) => <th key={q.id} scope="col">{questionLabel(t, q)}</th>)}
          <th scope="col"><span className="bc-visually-hidden">{t("webinar.actions")}</span></th>
        </tr></thead>
        <tbody>
          {rows.map((r) => <tr key={r.id}>
            <td>{waiting(r.status) && <input type="checkbox" aria-label={t("webinar.choose", { name: r.name })} checked={chosen.has(r.id)}
              onChange={() => toggle(r.id)} />}</td>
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
      {mailing && <WebinarMails meetingId={meeting.id} title={meeting.title} />}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" aria-pressed={mailing} onClick={() => setMailing((on) => !on)}>{t("webinar.mails")}</button>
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

/** A registration start or end time: a switch, then a local time to save; turning it off takes the saved one away. */
function RegistrationTime({ label, timeLabel, saveLabel, saved, first, last, onSave }: {
  label: string; timeLabel: string; saveLabel: string; saved: string | null; first: Date; last: Date; onSave: (value: string | null) => Promise<void>;
}) {
  const [draft, setDraft] = useState<string | null>(null);
  const value = draft ?? (saved ? localInput(new Date(saved)) : "");
  const on = saved !== null || draft !== null;
  return <>
    <label><input type="checkbox" checked={on}
      onChange={(e) => { if (e.target.checked) setDraft(localInput(first)); else { setDraft(null); if (saved) void onSave(null); } }} />{label}</label>
    {on && <div className="bc-webinar-time">
      <input type="datetime-local" aria-label={timeLabel} value={value} max={localInput(last)} onChange={(e) => setDraft(e.target.value)} />
      <button type="button" disabled={!value || draft === null} onClick={() => void onSave(value).then(() => setDraft(null))}>{saveLabel}</button>
    </div>}
  </>;
}

/** When the first reminder may go: from an hour ("a minimum of one hour before the event starts") to a week before. */
const REMINDER_HOURS = [1, 2, 4, 12, 24, 48, 72, 168];

const INSIGHT_KEYS = ["pageViews", "registered", "pending", "waitlisted", "rejected", "cancelled", "attended"] as const;

function csvCell(value: string): string {
  return /[",\r\n]/.test(value) ? `"${value.replace(/"/g, '""')}"` : value;
}

/** Sign-ups per day (T-876): one bar per day, the count beside it, the most recent 30 days that had any. */
function DailySignUps({ daily, locale }: { daily: { date: string; registrations: number }[]; locale: string }) {
  const { t } = useTranslation();
  const shown = daily.slice(-30);
  const top = Math.max(...shown.map((d) => d.registrations), 1);
  const format = new Intl.DateTimeFormat(locale, { day: "numeric", month: "short", timeZone: "UTC" });
  return <figure className="bc-webinar-daily">
    <figcaption>{t("webinar.dailySignUps")}</figcaption>
    <ol>
      {shown.map((d) => <li key={d.date} aria-label={t("webinar.dailySignUpsOn", { date: format.format(new Date(`${d.date}T00:00:00Z`)), count: d.registrations })}>
        <span className="bc-webinar-daily-date">{format.format(new Date(`${d.date}T00:00:00Z`))}</span>
        <span className="bc-webinar-daily-bar" style={{ width: `${(d.registrations / top) * 100}%` }} />
        <span className="bc-webinar-daily-count">{d.registrations}</span>
      </li>)}
    </ol>
  </figure>;
}
