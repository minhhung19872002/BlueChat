import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { useSession } from "../../store/session";
import { ChannelType } from "../../api/types";
import { meetingsApi, type Meeting } from "../../api/meetings";
import { zonedInstant } from "./calendarDates";
import { Scheduler } from "./Scheduler";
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
export function NewMeetingDialog({ day, timeZone, onClose, onCreated }: {
  day: Date; timeZone: string; onClose: () => void; onCreated: (meeting: Meeting) => void;
}) {
  const { t } = useTranslation();
  const [title, setTitle] = useState("");
  const [date, setDate] = useState(day.toISOString().slice(0, 10));
  const [time, setTime] = useState("09:00");
  const [minutes, setMinutes] = useState(30);
  const [repeat, setRepeat] = useState("none");
  const [end, setEnd] = useState<RepeatEnd>({ kind: "count", count: 10 });
  const [details, setDetails] = useState("");
  const [invitees, setInvitees] = useState<Invitee[]>([]);
  // "Add channel" (T-142): one standard or shared channel of a team I am in; private channels cannot hold meetings.
  const [channel, setChannel] = useState("");
  const teams = useQuery({ queryKey: ["teams"], queryFn: () => api.teams() });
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
    if (!privateAllowed && !channel && channels[0]) setChannel(channels[0].key);
  }, [privateAllowed, channel, channels]);
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [created, setCreated] = useState<{ meeting: Meeting; passcode: string } | null>(null);
  // A room of the organisation (T-511): each shows whether it is free at the chosen time, before the meeting is sent.
  const [room, setRoom] = useState("");
  const [roomHours, roomMinutes] = time.split(":").map(Number);
  const startAt = date && time ? zonedInstant(new Date(`${date}T00:00:00Z`), (roomHours ?? 0) * 60 + (roomMinutes ?? 0), timeZone) : null;
  const from = startAt && !Number.isNaN(startAt.getTime()) ? startAt.toISOString() : "";
  const to = from ? new Date(new Date(from).getTime() + minutes * 60_000).toISOString() : "";
  const rooms = useQuery({ queryKey: ["meeting-rooms", from, to], queryFn: () => meetingsApi.bookableRooms(from, to), enabled: from !== "" });
  const chosenRoom = (rooms.data ?? []).find((r) => r.id === room);
  // Narrowing the rooms (T-513): by building and by the seats asked for (the hint is everyone invited and me).
  const buildings = [...new Set((rooms.data ?? []).map((r) => r.building).filter((b): b is string => !!b))].sort();
  const [building, setBuilding] = useState("");
  const [seats, setSeats] = useState("");
  const neededSeats = Number(seats) || 0;
  const shownRooms = (rooms.data ?? []).filter((r) => r.id === room
    || ((!building || r.building === building) && (neededSeats === 0 || (r.capacity ?? 0) >= neededSeats)));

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
      const result = await meetingsApi.create({
        title: title.trim(), descriptionHtml: details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null,
        startAt: start.toISOString(), endAt: new Date(start.getTime() + minutes * 60_000).toISOString(), timeZone,
        recurrence: withEnd(REPEATS[repeat]!(new Date(`${date}T00:00:00Z`)), end, timeZone),
        invitees: invitees.map((i) => (i.userId ? { userId: i.userId, required: i.required } : { email: i.email, required: i.required })),
        ...(channel ? { teamId: channel.split("/")[0], channelId: channel.split("/")[1] } : {}),
      });
      // The room is booked once the meeting exists; if someone took it meanwhile, the meeting stays without it and says so.
      let meeting = result.meeting;
      if (room) {
        try {
          meeting = await meetingsApi.setRoom(meeting.id, room);
        } catch (failure) {
          setError(failure instanceof Error ? failure.message : t("meeting.failed"));
        }
      }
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
  const createRef = useRef(create);
  createRef.current = create;
  useEffect(() => {
    if (created) return;
    const onKey = (event: KeyboardEvent) => {
      const command = (event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey;
      if (command && (event.code === "KeyS" || event.key === "Enter")) {
        event.preventDefault(); // never the browser's "save page"
        if (ready) void createRef.current();
      } else if (event.key === "Escape" && !event.ctrlKey && !event.altKey && !event.metaKey) {
        event.preventDefault();
        if (!typed || window.confirm(t("meeting.discardDraft"))) onClose();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [created, ready, typed, onClose, t]);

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

  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.new")}>
      <h2>{t("meeting.new")}</h2>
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
      <label>{t("meeting.repeat")}
        <select value={repeat} onChange={(e) => setRepeat(e.target.value)}>
          {Object.keys(REPEATS).map((key) => <option key={key} value={key}>{t(`meeting.repeat_${key}`)}</option>)}
        </select>
      </label>
      {repeat !== "none" && <fieldset className="bc-meeting-repeat-end">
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
      <label>{t("meeting.people")}
        <input value={query} placeholder={t("meeting.peopleHint")} onChange={(e) => setQuery(e.target.value)} />
      </label>
      {(found.length > 0 || isEmail) && <ul className="bc-meeting-found">
        {found.filter((p) => !invitees.some((i) => i.userId === p.userId)).map((p) => (
          <li key={p.userId}><button type="button" onClick={() => add({ key: p.userId, label: p.displayName, userId: p.userId, required: true })}>{p.displayName}</button></li>
        ))}
        {isEmail && <li><button type="button" onClick={() => add({ key: email.toLowerCase(), label: email, email, required: true })}>{t("meeting.inviteEmail", { email })}</button></li>}
      </ul>}
      {invitees.length > 0 && <ul className="bc-meeting-invitees" aria-label={t("meeting.people")}>
        {invitees.map((i) => (
          <li key={i.key}>
            <span>{i.label}</span>
            <label><input type="checkbox" checked={i.required} onChange={(e) => setInvitees((list) => list.map((x) => x.key === i.key ? { ...x, required: e.target.checked } : x))} />{t("meeting.required")}</label>
            <button type="button" aria-label={t("meeting.remove", { name: i.label })} onClick={() => setInvitees((list) => list.filter((x) => x.key !== i.key))}>×</button>
          </li>
        ))}
      </ul>}
      <Scheduler date={date} timeZone={timeZone} time={time} minutes={minutes} onPick={setTime}
        people={schedulerPeople} />
      {(rooms.data?.length ?? 0) > 0 && <div className="bc-meeting-when">
        {buildings.length > 1 && <label>{t("meeting.roomBuilding")}
          <select value={building} onChange={(e) => setBuilding(e.target.value)}>
            <option value="">{t("meeting.anyBuilding")}</option>
            {buildings.map((b) => <option key={b} value={b}>{b}</option>)}
          </select></label>}
        <label>{t("meeting.roomSeats")}
          <input type="number" min={1} max={10000} value={seats} placeholder={String(invitees.length + 1)} onChange={(e) => setSeats(e.target.value)} /></label>
      </div>}
      {(rooms.data?.length ?? 0) > 0 && <label>{t("meeting.room")}
        <select value={room} onChange={(e) => setRoom(e.target.value)}>
          <option value="">{t(shownRooms.length === 0 ? "meeting.noRoomFits" : "meeting.noRoom")}</option>
          {shownRooms.map((r) => <option key={r.id} value={r.id} disabled={r.available === false && r.id !== room}>
            {[r.name, r.building, r.capacity ? t("meeting.roomCapacity", { count: r.capacity }) : null].filter(Boolean).join(" · ")}
            {" — "}{t(r.available === false ? "meeting.roomBusy" : "meeting.roomFree")}</option>)}
        </select>
      </label>}
      {chosenRoom?.available === false && <p role="alert">{t("meeting.roomTaken", { name: chosenRoom.name })}</p>}
      {channelAllowed && <label>{t("meeting.channel")}
        <select value={channel} onChange={(e) => setChannel(e.target.value)}>
          {privateAllowed && <option value="">{t("meeting.noChannel")}</option>}
          {channels.map((c) => <option key={c.key} value={c.key}>{c.label}</option>)}
        </select>
      </label>}
      <label>{t("meeting.details")}<textarea value={details} maxLength={4000} onChange={(e) => setDetails(e.target.value)} /></label>
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={!title.trim() || chosenRoom?.available === false} title="Ctrl+S" onClick={() => void create()}>{t("meeting.send")}</button>
      </div>
    </div>
  );
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
