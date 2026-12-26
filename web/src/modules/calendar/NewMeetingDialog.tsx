import { useQuery } from "@tanstack/react-query";
import { useSendShortcuts } from "./useSendShortcuts";
import { meetingLabelsApi } from "../../api/meetingLabels";
import { meetingTemplatesApi } from "../../api/meetingTemplates";
import { calendarsApi } from "../../api/calendars";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { PersonFace } from "../../presence/PersonPhoto";
import { useSession } from "../../store/session";
import { ChannelType } from "../../api/types";
import { MEETING_CATEGORIES, meetingsApi, type Meeting } from "../../api/meetings";
import { civilDayOf, zonedInstant } from "./calendarDates";
import { Scheduler } from "./Scheduler";
import { bookChosenRoom, formSpan, useRoomChoice } from "./RoomChoice";
import { CopyMeetingLink, meetingLink } from "./CopyMeetingLink";
import "./CalendarWorkspace.css";

interface Invitee { key: string; label: string; userId?: string; email?: string; required: boolean }

const DURATIONS = [15, 30, 45, 60, 90, 120];

/** Repeat choices (T-141) as RRULEs (RFC 5545), without their end. */
export const REPEATS: Record<string, (day: Date) => string | null> = {
  none: () => null,
  weekdays: () => "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR",
  weekly: (day) => `FREQ=WEEKLY;BYDAY=${["SU", "MO", "TU", "WE", "TH", "FR", "SA"][day.getUTCDay()]}`,
  biweekly: (day) => `FREQ=WEEKLY;INTERVAL=2;BYDAY=${["SU", "MO", "TU", "WE", "TH", "FR", "SA"][day.getUTCDay()]}`,
  monthly: () => "FREQ=MONTHLY",
};

/** How a series ends: after some meetings (COUNT, at most 999 as the server takes) or on a day (UNTIL, the end of that day in the zone, in UTC). */
export type RepeatEnd = { kind: "count"; count: number } | { kind: "until"; day: string };

export function withEnd(rule: string | null, end: RepeatEnd, timeZone: string): string | null {
  if (rule === null) return null;
  if (end.kind === "count") return `${rule};COUNT=${Math.min(999, Math.max(1, Math.round(end.count)))}`;
  const last = zonedInstant(new Date(`${end.day}T00:00:00Z`), 24 * 60 - 1, timeZone);
  return `${rule};UNTIL=${last.toISOString().replace(/[-:]/g, "").slice(0, 15)}Z`;
}

/**
 * A new meeting (T-140): title, day and time in the person's time zone, length, people from the organisation or by
 * e-mail (required or optional), details. Once created, its join code and passcode are shown (the passcode only now).
 */
/** The wall-clock time ("HH:MM") of an instant in a time zone. */
function wallTime(instant: Date, timeZone: string): string {
  const parts = new Intl.DateTimeFormat("en-GB", { timeZone, hour: "2-digit", minute: "2-digit", hourCycle: "h23" }).formatToParts(instant);
  return `${parts.find((p) => p.type === "hour")?.value ?? "09"}:${parts.find((p) => p.type === "minute")?.value ?? "00"}`;
}

/** A meeting's details as plain text, for the form's details box. */
function plainText(html: string | null): string {
  if (!html) return "";
  return (new DOMParser().parseFromString(html, "text/html").body.textContent ?? "").trim();
}

export function NewMeetingDialog({ day, startMinute, timeZone, onClose, onCreated, initialChannel = "", owner, from, edit }: {
  /** Minutes since midnight of the time chosen on the calendar's grid (T-957); 09:00 otherwise. */
  startMinute?: number;
  day: Date; timeZone: string; onClose: () => void; onCreated: (meeting: Meeting) => void;
  /**
   * "Duplicate event" (T-795; Microsoft Support "Schedule a meeting in Microsoft Teams", read 2026-12-20: "To create a separate meeting
   * with its own link and meeting resources, schedule a new meeting or use Duplicate event."): the form starts with this meeting's title,
   * time, length, details and invitees; what is sent is a new meeting, with its own join link, passcode and chat.
   */
  from?: Meeting;
  /**
   * Editing a one-off meeting I organise (T-796; same page: "You can also change the meeting time by opening the meeting details, choosing a
   * new time, and selecting Send update."): its title, time, length, details and invitees; the Scheduler leaves this meeting out.
   * A series (T-946) is edited as a whole, in its own time zone: every occurrence gets the new time; its pattern stays unless another is chosen.
   * One occurrence of it (T-960) has its own time, title and details; who is invited is the series'.
   */
  edit?: Meeting;
  /** Scheduled on someone else's calendar I may edit (T-560): theirs, without a room; in one of my channels the owner is in too (T-833). */
  owner?: { userId: string; name: string };
  /** "teamId/channelId": scheduled from that channel's calendar (T-547). */
  initialChannel?: string;
}) {
  const { t } = useTranslation();
  const source = edit ?? from;
  const [title, setTitle] = useState(source?.title ?? "");
  // "selecting Category at the top of the scheduling form" (T-727): my own categories, set once the meeting exists.
  const [categories, setCategories] = useState<string[]>([]);
  const [date, setDate] = useState((source ? civilDayOf(new Date(source.startAt), timeZone) : day).toISOString().slice(0, 10));
  const [time, setTime] = useState(source ? wallTime(new Date(source.startAt), timeZone) : `${String(Math.floor((startMinute ?? 540) / 60)).padStart(2, "0")}:${String((startMinute ?? 540) % 60).padStart(2, "0")}`);
  const [minutes, setMinutes] = useState(source ? Math.max(5, Math.round((new Date(source.endAt).getTime() - new Date(source.startAt).getTime()) / 60_000)) : 30);
  const one = edit?.recurrence ? edit.occurrenceStart ?? null : null;
  const series = !!edit?.recurrence && !one;
  // Which of the offered patterns the series has, when it is one of them.
  const pattern = Object.keys(REPEATS).find((key) => key !== "none" && REPEATS[key]!(civilDayOf(new Date(edit?.startAt ?? 0), timeZone)) === edit?.recurrence?.replace(/;(COUNT|UNTIL)=[^;]*/g, ""));
  const [repeat, setRepeat] = useState(series ? "keep" : "none");
  const [end, setEnd] = useState<RepeatEnd>({ kind: "count", count: 10 });
  const [details, setDetails] = useState(() => plainText(source?.descriptionHtml ?? null));
  const [invitees, setInvitees] = useState<Invitee[]>(() => (source?.invitees ?? []).filter((i) => i.userId || i.email).map((i) => ({
    key: i.userId ?? i.email!, label: i.displayName ?? i.email ?? "", userId: i.userId ?? undefined, email: i.userId ? undefined : i.email ?? undefined, required: i.required })));
  // "Add channel" (T-142): one standard or shared channel of a team I am in; private channels cannot hold meetings.
  const [channel, setChannel] = useState(initialChannel);
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => api.teams() });
  // Meeting templates (T-608): the organisation's preset options, chosen when scheduling.
  const templates = useQuery({ queryKey: ["meeting-templates"], queryFn: meetingTemplatesApi.list });
  const [template, setTemplate] = useState("");
  // The sensitivity label (T-610): required by the meeting policy while the organisation has labels; a template may lock its own.
  const labels = useQuery({ queryKey: ["meeting-labels"], queryFn: meetingLabelsApi.list });
  const [label, setLabel] = useState("");
  const labelRequired = useSession((s) => s.me?.requireMeetingLabel) === true;
  const chosenTemplate = templates.data?.find((item) => item.id === template);
  const labelLocked = !!chosenTemplate?.locked.includes("labelId");
  const defaultLabel = labels.data?.find((item) => item.default)?.id ?? "";
  // What the meeting will carry: the template's locked label, mine, the template's, or the organisation's default.
  const templateLabel = String(chosenTemplate?.values.labelId ?? "");
  const effectiveLabel = labelLocked ? templateLabel : label || templateLabel || defaultLabel;
  const labelMissing = labelRequired && (labels.data?.length ?? 0) > 0 && !effectiveLabel;
  const channels = (teams.data ?? []).filter((team) => !team.archived).flatMap((team) => team.channels
    .filter((c) => c.type !== ChannelType.Private).map((c) => ({ key: `${team.id}/${c.id}`, label: `${team.name} › ${c.name}` })));
  // The meeting policy (BUG-134): without private scheduling a meeting goes in a channel; without channel scheduling, in none.
  const privateAllowed = useSession((s) => s.me?.scheduleMeetings) !== false;
  const channelAllowed = useSession((s) => s.me?.scheduleChannelMeetings) !== false;
  // The scheduler (T-347): me and the people of my organisation invited, once someone is.
  const myId = useSession((s) => s.me?.userId);
  const invitedPeople = invitees.filter((i) => i.userId).map((i) => ({ userId: i.userId!, label: i.label }));
  const schedulerPeople = invitedPeople.length === 0 ? [] : [...(myId ? [{ userId: myId, label: t("chat.you") }] : []), ...invitedPeople];
  useEffect(() => {
    // For someone else's calendar their policy applies, which the server checks as them.
    if (!owner && !privateAllowed && !channel && channels[0]) setChannel(channels[0].key);
  }, [owner, privateAllowed, channel, channels]);
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [created, setCreated] = useState<{ meeting: Meeting; passcode: string } | null>(null);
  // A room of the organisation (T-511, T-513): each shows whether it is free at the chosen time, before the meeting is sent.
  const span = formSpan(date, time, minutes, timeZone);
  const roomChoice = useRoomChoice(span.from, span.to, invitees.length + 1);
  const room = roomChoice.room;

  useEffect(() => {
    if (query.trim().length < 2 || query.includes("@")) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void api.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);

  const add = (invitee: Invitee) => {
    setInvitees((list) => list.some((i) => i.key === invitee.key) ? list : [...list, invitee]);
    setQuery("");
  };
  const email = query.trim();
  const isEmail = /^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email);

  const sending = useRef(false);
  const create = async () => {
    if (sending.current) return;
    sending.current = true;
    setError(null);
    const [hours, mins] = time.split(":").map(Number);
    const start = zonedInstant(new Date(`${date}T00:00:00Z`), (hours ?? 0) * 60 + (mins ?? 0), timeZone);
    try {
      if (edit) {
        // Details left as they were keep their formatting.
        const descriptionHtml = details.trim() === plainText(edit.descriptionHtml) ? edit.descriptionHtml : details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null;
        if (one) {
          onCreated(await meetingsApi.editOccurrence(edit.id, one, { title: title.trim(), descriptionHtml: descriptionHtml ?? "",
            startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString() }));
          onClose();
          return;
        }
        const updated = await meetingsApi.update(edit.id, {
          title: title.trim(), descriptionHtml, startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString(), timeZone,
          recurrence: repeat === "keep" || !series ? edit.recurrence : withEnd(REPEATS[repeat]!(new Date(`${date}T00:00:00Z`)), end, timeZone),
          invitees: invitees.map((i) => (i.userId ? { userId: i.userId, required: i.required } : { email: i.email, required: i.required })),
        });
        onCreated(updated);
        onClose();
        return;
      }
      const input = {
        title: title.trim(), descriptionHtml: details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null,
        startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString(), timeZone,
        recurrence: withEnd(REPEATS[repeat]!(new Date(`${date}T00:00:00Z`)), end, timeZone),
        invitees: invitees.map((i) => (i.userId ? { userId: i.userId, required: i.required } : { email: i.email, required: i.required })),
        ...(channel ? { teamId: channel.split("/")[0], channelId: channel.split("/")[1] } : {}),
        ...(template ? { templateId: template } : {}),
        ...(label && !labelLocked ? { labelId: label } : {}),
      };
      const result = owner ? await calendarsApi.createMeeting(owner.userId, input) : await meetingsApi.create(input);
      // The room is booked once the meeting exists; if someone took it meanwhile, the meeting stays without it and says so.
      const booked = owner ? result.meeting : await bookChosenRoom(result.meeting, room, setError, t("meeting.failed"));
      const meeting = !owner && categories.length > 0 ? await meetingsApi.setCategories(booked.id, categories).catch(() => booked) : booked;
      setCreated({ ...result, meeting });
      onCreated(meeting);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("meeting.failed"));
    } finally {
      sending.current = false;
    }
  };
  // "Save or send meeting request." Ctrl+S (T-394), "Send a meeting." Ctrl+Enter and "Discard draft." Esc (T-397) (Microsoft Support
  // "Keyboard shortcuts for Microsoft Teams", read 2026-12-14). Discarding something typed asks first.
  const ready = !created && title.trim().length > 0;
  const typed = title.trim().length > 0 || details.trim().length > 0 || invitees.length > 0;
  useSendShortcuts({ active: !created, ready, typed, send: create, onClose, discardPrompt: t("meeting.discardDraft") });

  if (created) {
    return (
      <div className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.created")}>
        <h2>{t("meeting.created")}</h2>
        <p>{created.meeting.title}</p>
        {error && <p role="alert">{error}</p>}
        <dl>
          <dt>{t("meeting.joinCode")}</dt><dd>{created.meeting.joinCode.replace(/(\d{3})(?=\d)/g, "$1 ")}</dd>
          <dt>{t("meeting.passcode")}</dt><dd>{created.passcode}</dd>
          {created.meeting.roomName && <><dt>{t("meeting.room")}</dt><dd>{created.meeting.roomName}</dd></>}
          <dt>{t("meeting.link")}</dt><dd><code>{meetingLink(created.meeting.joinCode)}</code> <CopyMeetingLink joinCode={created.meeting.joinCode} /></dd>
        </dl>
        <p className="bc-meeting-hint">{t("meeting.passcodeOnce")}</p>
        <button type="button" onClick={onClose}>{t("meeting.done")}</button>
      </div>
    );
  }

  const heading = t(!edit ? "meeting.new" : series ? "meeting.editSeries" : one ? "meeting.editOne" : "meeting.editTitle");
  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={heading}>
      <h2>{heading}</h2>
      {one && <p className="bc-meeting-note">{t("meeting.editOneHint")}</p>}
      {series && <p className="bc-meeting-note">{t("meeting.editSeriesHint")}</p>}
      {!edit && (templates.data?.length ?? 0) > 0 && <label>{t("meeting.template")}
        <select value={template} onChange={(e) => setTemplate(e.target.value)}>
          <option value="">{t("meeting.templateNone")}</option>
          {/* The organisation's, then "Your templates" (T-753). */}
          {templates.data?.filter((item) => !item.personal).map((item) => <option key={item.id} value={item.id} title={item.description ?? undefined}>{item.name}</option>)}
          {templates.data?.some((item) => item.personal) && <optgroup label={t("meetingTemplates.yours")}>
            {templates.data.filter((item) => item.personal).map((item) => <option key={item.id} value={item.id} title={item.description ?? undefined}>{item.name}</option>)}
          </optgroup>}
        </select>
      </label>}
      {!edit && (labels.data?.length ?? 0) > 0 && <label>{t("meetingOptions.label")}
        <select value={labelLocked ? effectiveLabel : label} disabled={labelLocked} onChange={(e) => setLabel(e.target.value)}>
          {/* Without a choice the default label (if any) goes on; a required label has no "none". */}
          {!labelRequired && <option value="">{defaultLabel ? t("meeting.labelDefault") : t("meetingOptions.labelNone")}</option>}
          {labelRequired && <option value="" disabled>{t("meeting.labelChoose")}</option>}
          {labels.data?.map((item) => <option key={item.id} value={item.id}>{item.name}</option>)}
        </select>
      </label>}
      {!edit && labelMissing && <p className="bc-meeting-note">{t("meeting.labelRequired")}</p>}
      {!owner && !edit && <span className="bc-calendar-categories" role="group" aria-label={t("meeting.category")}>
        {t("meeting.category")}
        {MEETING_CATEGORIES.map((c) => <button key={c} type="button" className={`bc-calendar-category bc-cat-${c}`} aria-pressed={categories.includes(c)}
          aria-label={t(`meeting.category_${c}`)} title={t(`meeting.category_${c}`)}
          onClick={() => setCategories((all) => (all.includes(c) ? all.filter((x) => x !== c) : [...all, c]))} />)}</span>}
      <label>{t("meeting.title")}<input value={title} maxLength={256} onChange={(e) => setTitle(e.target.value)} /></label>
      <div className="bc-meeting-when">
        <label>{t(series ? "meeting.seriesFrom" : "meeting.date")}<input type="date" value={date} disabled={repeat === "keep"} onChange={(e) => setDate(e.target.value)} /></label>
        <label>{t("meeting.time")}<input type="time" value={time} onChange={(e) => setTime(e.target.value)} /></label>
        <label>{t("meeting.length")}
          <select value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
            {[...new Set([...DURATIONS, minutes])].sort((a, b) => a - b).map((m) => <option key={m} value={m}>{t("meeting.minutes", { count: m })}</option>)}
          </select>
        </label>
      </div>
      {(!edit || series) && <label>{t("meeting.repeat")}
        <select value={repeat} onChange={(e) => setRepeat(e.target.value)}>
          {series && <option value="keep">{pattern ? t("meeting.repeatKeepNamed", { pattern: t(`meeting.repeat_${pattern}`) }) : t("meeting.repeatKeep")}</option>}
          {Object.keys(REPEATS).filter((key) => !series || key !== "none").map((key) => <option key={key} value={key}>{t(`meeting.repeat_${key}`)}</option>)}
        </select>
      </label>}
      {repeat !== "none" && repeat !== "keep" && <fieldset className="bc-meeting-repeat-end">
        <legend>{t("meeting.repeatEnds")}</legend>
        <label><input type="radio" name="bc-repeat-end" checked={end.kind === "count"} onChange={() => setEnd({ kind: "count", count: 10 })} />
          {t("meeting.repeatAfter")}
          <input type="number" min={1} max={999} aria-label={t("meeting.repeatCount")} disabled={end.kind !== "count"}
            value={end.kind === "count" ? end.count : 10} onChange={(e) => setEnd({ kind: "count", count: Number(e.target.value) || 1 })} />
          {t("meeting.repeatTimes")}</label>
        <label><input type="radio" name="bc-repeat-end" checked={end.kind === "until"} onChange={() => setEnd({ kind: "until", day: date })} />
          {t("meeting.repeatOn")}
          <input type="date" aria-label={t("meeting.repeatUntil")} disabled={end.kind !== "until"} min={date}
            value={end.kind === "until" ? end.day : date} onChange={(e) => setEnd({ kind: "until", day: e.target.value })} /></label>
      </fieldset>}
      <p className="bc-meeting-hint">{t("calendar.timeZone", { zone: timeZone })}</p>
      {!one && <label>{t("meeting.people")}
        <input value={query} placeholder={t("meeting.peopleHint")} onChange={(e) => setQuery(e.target.value)} />
      </label>}
      {(found.length > 0 || isEmail) && <ul className="bc-meeting-found">
        {found.filter((p) => !invitees.some((i) => i.userId === p.userId)).map((p) => (
          <li key={p.userId}><button type="button" onClick={() => add({ key: p.userId, label: p.displayName, userId: p.userId, required: true })}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>
        ))}
        {isEmail && <li><button type="button" onClick={() => add({ key: email.toLowerCase(), label: email, email, required: true })}>{t("meeting.inviteEmail", { email })}</button></li>}
      </ul>}
      {!one && invitees.length > 0 && <ul className="bc-meeting-invitees" aria-label={t("meeting.people")}>
        {invitees.map((i) => (
          <li key={i.key}>
            <span>{i.label}</span>
            <label><input type="checkbox" checked={i.required} onChange={(e) => setInvitees((list) => list.map((x) => x.key === i.key ? { ...x, required: e.target.checked } : x))} />{t("meeting.required")}</label>
            <button type="button" aria-label={t("meeting.remove", { name: i.label })} onClick={() => setInvitees((list) => list.filter((x) => x.key !== i.key))}>×</button>
          </li>
        ))}
      </ul>}
      <Scheduler date={date} timeZone={timeZone} time={time} minutes={minutes} onPick={setTime}
        people={schedulerPeople} except={edit?.id} />
      {!owner && !edit && roomChoice.view}
      {owner && <p>{t("calendar.onCalendarOf", { name: owner.name })}</p>}
      {/* Delegates schedule channel meetings for the calendar's owner too (T-833; Message Center MC1509796, updated 2026-11-12:
          "Administrative assistants and delegates will also be able to schedule channel meetings on behalf of others"); the owner must be in it. */}
      {(owner || channelAllowed) && !edit && <label>{t("meeting.channel")}
        <select value={channel} onChange={(e) => setChannel(e.target.value)}>
          {(owner || privateAllowed) && <option value="">{t("meeting.noChannel")}</option>}
          {channels.map((c) => <option key={c.key} value={c.key}>{c.label}</option>)}
        </select>
      </label>}
      <label>{t("meeting.details")}<textarea value={details} maxLength={4000} onChange={(e) => setDetails(e.target.value)} /></label>
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={!title.trim() || (!edit && (roomChoice.busy || labelMissing))} title="Ctrl+S" onClick={() => void create()}>{edit ? t("meeting.sendUpdate") : t("meeting.send")}</button>
      </div>
    </div>
  );
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
