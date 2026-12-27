import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { townHallsApi } from "../../api/townhalls";
import { webinarsApi } from "../../api/webinars";
import { useSession } from "../../store/session";
import { addDays, civilDayOf, clockValue, minuteOfDay, offeredStart, zonedInstant } from "../calendar/calendarDates";
import { bookChosenRoom, formSpan, useRoomChoice } from "../calendar/RoomChoice";
import { useSendShortcuts } from "../calendar/useSendShortcuts";
import { SavedTemplates, templateDetails } from "./SavedTemplates";
import "./WebinarPage.css";
import "../calendar/CalendarWorkspace.css";

const DURATIONS = [30, 60, 90, 120, 180, 240];

/**
 * A new town hall (T-189, docs/00 D61): title, time, presenters from the organisation, and who may watch — the organisation
 * or also people without an account. The link to share is shown once it is scheduled. With `from`, "Duplicate event" (T-1016): filled in from that
 * town hall, all but the day.
 */
export function NewTownHallDialog({ day, timeZone, from, onClose, onCreated }: {
  day: Date; timeZone: string; from?: Meeting; onClose: () => void; onCreated: (meeting: Meeting) => void;
}) {
  const { t } = useTranslation();
  // A copy keeps the time of day; where that has gone by (a past town hall is copied from its own day in the calendar), on the next day it has not.
  const [first] = useState(() => {
    const now = new Date();
    if (!from || zonedInstant(day, minuteOfDay(new Date(from.startAt), timeZone), timeZone) > now) return day;
    const today = civilDayOf(now, timeZone);
    return zonedInstant(today, minuteOfDay(new Date(from.startAt), timeZone), timeZone) > now ? today : addDays(today, 1);
  });
  const [title, setTitle] = useState(from?.title ?? "");
  const [date, setDate] = useState(first.toISOString().slice(0, 10));
  const [time, setTime] = useState(() => clockValue(from ? minuteOfDay(new Date(from.startAt), timeZone) : offeredStart(first, 10 * 60, timeZone)));
  const [minutes, setMinutes] = useState(() => from ? Math.round((Date.parse(from.endAt) - Date.parse(from.startAt)) / 60_000) : 60);
  const [details, setDetails] = useState(() => templateDetails(from));
  const [presenters, setPresenters] = useState<{ userId: string; displayName: string }[]>([]);
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  // Kept to the organisation by the events policy: no public choice (BUG-145).
  const publicAllowed = useSession((s) => s.me?.publicTownHalls !== false);
  const [isPublic, setPublic] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // A room for the event, free or busy at its time before it is scheduled (T-523).
  const span = formSpan(date, time, minutes, timeZone);
  const roomChoice = useRoomChoice(span.from, span.to, presenters.length + 1);
  const [created, setCreated] = useState<Meeting | null>(null);
  const [templateId, setTemplateId] = useState("");
  // Who presents and who may watch are the copied town hall's; external presenters and other invited people come along on the server.
  const [copying, setCopying] = useState(from !== undefined);
  const [alongside, setAlongside] = useState(0);
  useEffect(() => {
    if (!from) return;
    let live = true;
    void Promise.all([meetingsApi.options(from.id), webinarsApi.externalPresenters(from.id)]).then(([options, external]) => {
      if (!live) return;
      setPresenters(from.invitees.flatMap((i) => i.userId && options.presenterIds.includes(i.userId) ? [{ userId: i.userId, displayName: i.displayName ?? "" }] : []));
      setPublic(publicAllowed && options.lobbyBypass === "Everyone");
      setAlongside(external.length + from.invitees.filter((i) => !i.userId || !options.presenterIds.includes(i.userId)).length);
      setCopying(false);
    }).catch((failure: unknown) => { if (live) setError(failure instanceof Error && failure.message ? failure.message : t("meeting.failed")); });
    return () => { live = false; };
  }, [from?.id]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void api.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);

  const create = async () => {
    setError(null);
    const [hours, mins] = time.split(":").map(Number);
    const start = zonedInstant(new Date(`${date}T00:00:00Z`), (hours ?? 0) * 60 + (mins ?? 0), timeZone);
    try {
      const scheduled = await townHallsApi.create({
        title: title.trim(), descriptionHtml: from && details === templateDetails(from) ? from.descriptionHtml : details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null,
        startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString(), timeZone,
        presenterIds: presenters.map((p) => p.userId), public: isPublic, ...(templateId ? { templateId } : {}), ...(from ? { duplicateOf: from.id } : {}),
      });
      const meeting = await bookChosenRoom(scheduled, roomChoice.room, setError, t("meeting.failed"));
      setCreated(meeting);
      onCreated(meeting);
    } catch (failure) {
      setError(failure instanceof Error && failure.message ? failure.message : t("meeting.failed"));
    }
  };

  // Ctrl+S / Ctrl+Enter schedule it, Esc discards (T-846, as for meetings: T-394, T-397).
  useSendShortcuts({ active: !created, ready: title.trim().length > 0 && !roomChoice.busy && !copying,
    typed: title.trim() !== (from?.title ?? "") || details !== templateDetails(from),
    send: create, onClose, discardPrompt: t("meeting.discardDraft") });

  if (created) {
    return (
      <div className="bc-meeting-dialog" role="dialog" aria-label={t("townHall.created")}>
        <h2>{t("townHall.created")}</h2>
        <p>{created.title}</p>
        <label>{t("townHall.link")}<input readOnly value={`${window.location.origin}/meet/${created.joinCode}`} onFocus={(e) => e.target.select()} /></label>
        <p className="bc-meeting-hint">{t("townHall.linkHint")}</p>
        <button type="button" onClick={onClose}>{t("meeting.done")}</button>
      </div>
    );
  }

  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t(from ? "townHall.duplicate" : "townHall.new")}>
      <h2>{t(from ? "townHall.duplicate" : "townHall.new")}</h2>
      {from && <p className="bc-meeting-hint">{t("townHall.duplicateHint")}{alongside > 0 && ` ${t("townHall.duplicateAlongside", { count: alongside })}`}</p>}
      {!from && <SavedTemplates townHall value={templateId} onChoose={(chosen) => {
        setTemplateId(chosen?.id ?? "");
        if (!chosen) return;
        setTitle(chosen.title);
        setDetails(templateDetails(chosen));
        setMinutes(chosen.minutes);
        setPresenters(chosen.presenters);
        setPublic(publicAllowed && chosen.townHallPublic === true);
      }} />}
      <label>{t("meeting.title")}<input value={title} maxLength={256} onChange={(e) => setTitle(e.target.value)} /></label>
      <div className="bc-meeting-when">
        <label>{t("meeting.date")}<input type="date" value={date} onChange={(e) => setDate(e.target.value)} /></label>
        <label>{t("meeting.time")}<input type="time" value={time} onChange={(e) => setTime(e.target.value)} /></label>
        <label>{t("meeting.length")}
          <select value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
            {[...new Set([...DURATIONS, minutes])].sort((a, b) => a - b).map((m) => <option key={m} value={m}>{t("meeting.minutes", { count: m })}</option>)}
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
        <legend>{t("townHall.audience")}</legend>
        <label><input type="radio" name="bc-townhall-audience" checked={!isPublic} onChange={() => setPublic(false)} />{t("webinar.private")}</label>
        {publicAllowed && <label><input type="radio" name="bc-townhall-audience" checked={isPublic} onChange={() => setPublic(true)} />{t("townHall.public")}</label>}
      </fieldset>
      <p className="bc-meeting-hint">{t("townHall.viewOnly")}</p>
      <label>{t("meeting.details")}<textarea value={details} maxLength={4000} onChange={(e) => setDetails(e.target.value)} /></label>
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={!title.trim() || roomChoice.busy || copying} onClick={() => void create()}>{t("webinar.schedule")}</button>
      </div>
    </div>
  );
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
