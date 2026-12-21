import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { Meeting } from "../../api/meetings";
import { webinarLink, webinarsApi, type WebinarQuestion } from "../../api/webinars";
import { useSession } from "../../store/session";
import { zonedInstant } from "../calendar/calendarDates";
import { bookChosenRoom, formSpan, useRoomChoice } from "../calendar/RoomChoice";
import { useSendShortcuts } from "../calendar/useSendShortcuts";
import { finished, RegistrationQuestionsEditor } from "./RegistrationQuestions";
import "./WebinarPage.css";
import "../calendar/CalendarWorkspace.css";

const DURATIONS = [30, 60, 90, 120, 180];

/**
 * A new webinar (T-185, T-187, docs/00 D60): title, time, presenters from the organisation, and how people register —
 * public or the organisation only, a capacity with or without a waitlist, manual approval, the organiser's questions.
 * Once created, the registration page's link is shown to share.
 */
export function NewWebinarDialog({ day, timeZone, onClose, onCreated }: {
  day: Date; timeZone: string; onClose: () => void; onCreated: (meeting: Meeting) => void;
}) {
  const { t } = useTranslation();
  const [title, setTitle] = useState("");
  const [date, setDate] = useState(day.toISOString().slice(0, 10));
  const [time, setTime] = useState("10:00");
  const [minutes, setMinutes] = useState(60);
  const [details, setDetails] = useState("");
  const [presenters, setPresenters] = useState<{ userId: string; displayName: string }[]>([]);
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  // Kept to the organisation by the events policy: no public choice (BUG-145).
  const publicAllowed = useSession((s) => s.me?.publicWebinars !== false);
  const questionTypes = useSession((s) => s.me?.registrationQuestions) ?? "AllQuestions";
  const [isPublic, setPublic] = useState(publicAllowed);
  const [capacity, setCapacity] = useState("");
  const [waitlist, setWaitlist] = useState(false);
  const [approval, setApproval] = useState(false);
  const [questions, setQuestions] = useState<WebinarQuestion[]>([]);
  const [error, setError] = useState<string | null>(null);
  // A room for the event, free or busy at its time before it is scheduled (T-523).
  const span = formSpan(date, time, minutes, timeZone);
  const roomChoice = useRoomChoice(span.from, span.to, presenters.length + 1);
  const [created, setCreated] = useState<Meeting | null>(null);
  // "Your saved templates" (T-862): one fills in all but the date and time.
  const templates = useQuery({ queryKey: ["event-templates"], queryFn: webinarsApi.templates, staleTime: 60_000 });
  const queryClient = useQueryClient();
  const [templateId, setTemplateId] = useState("");
  const applyTemplate = (id: string) => {
    setTemplateId(id);
    const chosen = templates.data?.find((item) => item.id === id);
    if (!chosen) return;
    setTitle(chosen.title);
    setDetails(chosen.descriptionHtml ? new DOMParser().parseFromString(chosen.descriptionHtml, "text/html").body.textContent?.trim() ?? "" : "");
    setMinutes(chosen.minutes);
    setPresenters(chosen.presenters);
    setPublic(publicAllowed && chosen.settings.public);
    setCapacity(chosen.settings.capacity === null ? "" : String(chosen.settings.capacity));
    setWaitlist(chosen.settings.waitlist);
    setApproval(chosen.settings.requireApproval);
    setQuestions(chosen.settings.questions);
  };
  const removeTemplate = () => {
    if (!templateId) return;
    void webinarsApi.removeTemplate(templateId).then(() => { setTemplateId(""); void queryClient.invalidateQueries({ queryKey: ["event-templates"] }); })
      .catch(() => undefined);
  };

  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void api.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);

  const seats = capacity.trim() ? Number(capacity) : null;
  // "Save" keeps a draft, "Publish site" makes the event page discoverable at once (T-860).
  const create = async (publish: boolean) => {
    setError(null);
    const [hours, mins] = time.split(":").map(Number);
    const start = zonedInstant(new Date(`${date}T00:00:00Z`), (hours ?? 0) * 60 + (mins ?? 0), timeZone);
    try {
      const scheduled = await webinarsApi.create({
        title: title.trim(), descriptionHtml: details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null,
        startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString(), timeZone,
        presenterIds: presenters.map((p) => p.userId),
        settings: {
          public: isPublic, capacity: seats, waitlist: waitlist && seats !== null, requireApproval: approval, registrationOpen: true,
          questions: questions.map(finished).filter((q): q is WebinarQuestion => q !== null),
        },
        publish,
      });
      const meeting = await bookChosenRoom(scheduled, roomChoice.room, setError, t("meeting.failed"));
      setCreated(meeting);
      onCreated(meeting);
    } catch (failure) {
      setError(failure instanceof Error && failure.message ? failure.message : t("meeting.failed"));
    }
  };

  // Ctrl+S / Ctrl+Enter schedule it, Esc discards (T-846, as for meetings: T-394, T-397).
  useSendShortcuts({ active: !created, ready: title.trim().length > 0 && !roomChoice.busy && !(seats !== null && !(seats >= 1 && seats <= 1000)), typed: title.trim().length > 0 || details.trim().length > 0,
    send: () => create(false), onClose, discardPrompt: t("meeting.discardDraft") });

  if (created) {
    return (
      <div className="bc-meeting-dialog" role="dialog" aria-label={t("webinar.created")}>
        <h2>{t("webinar.created")}</h2>
        <p>{created.title}</p>
        <label>{t("webinar.link")}<input readOnly value={webinarLink(created.joinCode)} onFocus={(e) => e.target.select()} /></label>
        <p className="bc-meeting-hint">{t("webinar.linkHint")}</p>
        <button type="button" onClick={onClose}>{t("meeting.done")}</button>
      </div>
    );
  }

  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t("webinar.new")}>
      <h2>{t("webinar.new")}</h2>
      {(templates.data?.length ?? 0) > 0 && <div className="bc-webinar-templates">
        <label>{t("webinar.savedTemplates")}<select value={templateId} onChange={(e) => applyTemplate(e.target.value)}>
          <option value="">{t("webinar.noTemplate")}</option>
          {templates.data!.map((item) => <option key={item.id} value={item.id} title={item.description ?? undefined}>{item.name}</option>)}
        </select></label>
        {templateId && <button type="button" onClick={removeTemplate}>{t("webinar.deleteTemplate")}</button>}
      </div>}
      <label>{t("meeting.title")}<input value={title} maxLength={256} onChange={(e) => setTitle(e.target.value)} /></label>
      <div className="bc-meeting-when">
        <label>{t("meeting.date")}<input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></label>
        <label>{t("meeting.time")}<input type="time" value={time} onChange={(e) => setTime(e.target.value)} /></label>
        <label>{t("meeting.length")}
          <select value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
            {DURATIONS.map((m) => <option key={m} value={m}>{t("meeting.minutes", { count: m })}</option>)}
          </select>
        </label>
      </div>
      <p className="bc-meeting-hint">{t("calendar.timeZone", { zone: timeZone })}</p>
      {roomChoice.view}
      <label>{t("webinar.presenters")}<input value={query} placeholder={t("webinar.presentersHint")} onChange={(e) => setQuery(e.target.value)} /></label>
      {found.length > 0 && <ul className="bc-meeting-found">
        {found.filter((p) => !presenters.some((x) => x.userId === p.userId)).map((p) => (
          <li key={p.userId}><button type="button" onClick={() => { setPresenters([...presenters, p]); setQuery(""); }}>{p.displayName}</button></li>
        ))}
      </ul>}
      {presenters.length > 0 && <ul className="bc-meeting-invitees" aria-label={t("webinar.presenters")}>
        {presenters.map((p) => <li key={p.userId}><span>{p.displayName}</span>
          <button type="button" aria-label={t("meeting.remove", { name: p.displayName })} onClick={() => setPresenters(presenters.filter((x) => x.userId !== p.userId))}>×</button></li>)}
      </ul>}
      <fieldset className="bc-webinar-settings">
        <legend>{t("webinar.registration")}</legend>
        {publicAllowed && <label><input type="radio" name="bc-webinar-audience" checked={isPublic} onChange={() => setPublic(true)} />{t("webinar.public")}</label>}
        <label><input type="radio" name="bc-webinar-audience" checked={!isPublic} onChange={() => setPublic(false)} />{t("webinar.private")}</label>
        <label>{t("webinar.capacity")}<input type="number" min={1} max={1000} value={capacity} placeholder={t("webinar.noLimit")}
          onChange={(e) => setCapacity(e.target.value)} /></label>
        <label><input type="checkbox" checked={waitlist} disabled={seats === null} onChange={(e) => setWaitlist(e.target.checked)} />{t("webinar.waitlist")}</label>
        <label><input type="checkbox" checked={approval} onChange={(e) => setApproval(e.target.checked)} />{t("webinar.approval")}</label>
      </fieldset>
      <RegistrationQuestionsEditor questions={questions} onChange={setQuestions} allowed={questionTypes} />
      <label>{t("meeting.details")}<textarea value={details} maxLength={4000} onChange={(e) => setDetails(e.target.value)} /></label>
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" disabled={!title.trim() || roomChoice.busy || (seats !== null && !(seats >= 1 && seats <= 1000))} onClick={() => void create(false)}>
          {t("webinar.saveDraft")}</button>
        <button type="button" className="bc-primary" disabled={!title.trim() || roomChoice.busy || (seats !== null && !(seats >= 1 && seats <= 1000))} onClick={() => void create(true)}>
          {t("webinar.publishSite")}</button>
      </div>
    </div>
  );
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
