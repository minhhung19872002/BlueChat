import { daysOf, spanText } from "./wholeDays";
import { useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { dateTimeFormat } from "../../dateFormats";
import { MeetingResponse } from "../../api/meetings";
import { NewMeetingDialog } from "./NewMeetingDialog";
import { zonedInstant } from "./calendarDates";
import { Modal } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { calendarsApi, type SharedCalendar, type SharedEvent } from "../../api/calendars";
import type { CalendarAccess } from "../../api/types";
import { useSession } from "../../store/session";
import { usePeopleSearch } from "../calls/peopleSearch";

const LEVELS: CalendarAccess[] = ["busy", "titles", "details", "edit", "delegate"];
const ORG_LEVELS = ["busy", "titles", "details"] as const;

interface CalendarGroup { name: string; members: string[] }

/**
 * Share my calendar (T-557; Microsoft Support "Share your calendar in Microsoft Teams", read 2026-12-15): people in my organisation,
 * each with "Can view when I'm busy", "Can view titles and locations" or "Can view all details".
 */
export function ShareCalendarDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const settings = useSession((s) => s.settings);
  const setSettings = useSession((s) => s.setSettings);
  const [shares, setShares] = useState<Record<string, CalendarAccess>>(settings.calendarShares ?? {});
  // General access for everyone in my organisation (T-558): "You can also adjust general access permissions for people in your org."
  const [orgAccess, setOrgAccess] = useState<"none" | "busy" | "titles" | "details">(settings.calendarOrgAccess ?? "none");
  const [query, setQuery] = useState("");
  const [failed, setFailed] = useState(false);
  const ids = Object.keys(shares);
  const found = usePeopleSearch(query).filter((p) => !ids.includes(p.userId));
  const names = useQueries({ queries: ids.map((id) => ({ queryKey: ["people", id], queryFn: () => api.person(id), staleTime: 300_000 })) });
  const save = () => {
    setFailed(false);
    void api.saveSettings({ ...settings, calendarShares: shares, calendarOrgAccess: orgAccess }).then((next) => { setSettings(next); onClose(); }).catch(() => setFailed(true));
  };
  return <Modal className="bc-calendar-form" open title={t("calendar.shareTitle")} onCancel={onClose} onOk={save} okText={t("calendar.share")} cancelText={t("chat.cancel")}>
    {ids.length > 0 && <ul className="bc-calendar-shares">{ids.map((id, index) => {
      const name = names[index]?.data?.displayName ?? t("app.loading");
      return <li key={id}>{name}
        <select aria-label={t("calendar.accessFor", { name })} value={shares[id]}
          onChange={(e) => setShares((all) => ({ ...all, [id]: e.target.value as CalendarAccess }))}>
          {LEVELS.map((level) => <option key={level} value={level}>{t(`calendar.access.${level}`)}</option>)}
        </select>
        <button type="button" aria-label={t("calendar.stopSharing", { name })}
          onClick={() => setShares((all) => Object.fromEntries(Object.entries(all).filter(([other]) => other !== id)))}>×</button>
      </li>;
    })}</ul>}
    <label>{t("calendar.orgAccess")}<select value={orgAccess} onChange={(e) => setOrgAccess(e.target.value as "none" | "busy" | "titles" | "details")}>
      <option value="none">{t("calendar.access.none")}</option>
      {ORG_LEVELS.map((level) => <option key={level} value={level}>{t(`calendar.access.${level}`)}</option>)}
    </select></label>
    <label>{t("calendar.shareWith")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
    {found.length > 0 && <ul>{found.slice(0, 8).map((p) => <li key={p.userId}>
      <button type="button" onClick={() => { setShares((all) => ({ ...all, [p.userId]: "busy" })); setQuery(""); }}>
        {t("calendar.addPerson", { name: p.displayName })}</button></li>)}</ul>}
    {failed && <p role="alert">{t("calendar.shareFailed")}</p>}
  </Modal>;
}

/** A calendar shown beside mine, with its events in the range and its colour (T-958). */
export interface ShownCalendar { userId: string; displayName: string; tone: string; events: SharedEvent[] }

/** Mine is blue; the others take these in the order the calendars are listed, so ticking one does not recolour another. */
const TONES = ["orange", "purple", "green", "red", "yellow"] as const;

/** One event of a calendar: nothing else of it starts at the same time with the same title. */
export const eventKey = (userId: string, e: SharedEvent) => `${userId}|${e.startAt}|${e.title ?? ""}`;

/**
 * Calendars shared with me, shown alongside mine for the selected day (T-557; Microsoft Support "View multiple calendars in Microsoft
 * Teams", read 2026-12-15: "select multiple different calendars to view those schedules alongside your own"). The ones I tick are
 * remembered on this device.
 */
export function OtherCalendars({ from, to, timeZone, onDay, day, mine, grid = false, onShown, chosen = null, onChosen }: { from: Date; to: Date; timeZone: string; onDay: (e: SharedEvent) => boolean;
  /** The selected day, for a new event on a calendar I may edit (T-560). */
  day?: Date;
  /** My own meetings of the day, merged in the combined view (T-561). */
  mine?: { startAt: string; endAt: string; title: string; allDay?: boolean; timeZone?: string | null }[];
  /** The events stand on the time grid (T-958): no list of them here, one that is chosen there opens. */
  grid?: boolean;
  onShown?: (calendars: ShownCalendar[], split: boolean) => void;
  chosen?: string | null;
  onChosen?: (key: string | null) => void }) {
  const { t, i18n } = useTranslation();
  const shared = useQuery({ queryKey: ["calendars", "shared"], queryFn: calendarsApi.sharedWithMe, staleTime: 60_000 });
  const queryClient = useQueryClient();
  const [creatingFor, setCreatingFor] = useState<SharedCalendar | null>(null);
  const reload = () => void queryClient.invalidateQueries({ queryKey: ["calendars"] });
  // Changing the title or time of a meeting the owner organises (T-564), in their time zone as I see it.
  const [editing, setEditing] = useState<{ ownerId: string; meetingId: string; title: string; date: string; time: string; length: number;
    /** Whole days (T-1008): the time zone whose dates they are. */
    wholeDaysIn: string | null;
    details: string; originalDetails: string; added: { userId: string; displayName: string }[]; invited: { userId: string; name: string }[];
    removed: string[] } | null>(null);
  // People to add to the meeting (T-569).
  const [personQuery, setPersonQuery] = useState("");
  const personFound = usePeopleSearch(editing ? personQuery : "");
  const startEdit = (ownerId: string, e: SharedEvent) => {
    const parts = dateTimeFormat("en-CA", { timeZone, year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hourCycle: "h23" })
      .formatToParts(new Date(e.startAt));
    const part = (type: string) => parts.find((p) => p.type === type)?.value ?? "00";
    const details = e.descriptionHtml ? new DOMParser().parseFromString(e.descriptionHtml, "text/html").body.textContent?.trim() ?? "" : "";
    // Whole days (T-1008) are named by an hour in the middle of the first and of the last.
    const { first, last } = daysOf(e, timeZone);
    setEditing({ ownerId, meetingId: e.meetingId!, title: e.title ?? "", date: e.allDay ? first.toISOString().slice(0, 10) : `${part("year")}-${part("month")}-${part("day")}`,
      time: e.allDay ? "12:00" : `${part("hour")}:${part("minute")}`, wholeDaysIn: e.allDay ? e.timeZone ?? timeZone : null,
      length: e.allDay ? last.getTime() - first.getTime() + 3_600_000 : new Date(e.endAt).getTime() - new Date(e.startAt).getTime(), details, originalDetails: details, added: [],
      invited: e.invitees ?? [], removed: [] });
    setPersonQuery("");
  };
  const saveEdit = () => {
    if (!editing || !editing.title.trim()) return;
    const [y, mo, d] = editing.date.split("-").map(Number);
    const [h, mi] = editing.time.split(":").map(Number);
    const start = zonedInstant(new Date(Date.UTC(y!, mo! - 1, d!)), h! * 60 + mi!, editing.wholeDaysIn ?? timeZone);
    void calendarsApi.updateMeeting(editing.ownerId, editing.meetingId, { title: editing.title.trim(), startAt: start.toISOString(),
      endAt: new Date(start.getTime() + editing.length).toISOString(),
      ...(editing.details !== editing.originalDetails ? { descriptionHtml: editing.details.trim() ? `<p>${escapeHtml(editing.details.trim())}</p>` : "" } : {}),
      ...(editing.added.length > 0 ? { addUserIds: editing.added.map((p) => p.userId) } : {}),
      ...(editing.removed.length > 0 ? { removeUserIds: editing.removed } : {}) }).then(() => { setEditing(null); reload(); }).catch(() => undefined);
  };
  const [shown, setShownState] = useState<string[]>(() => {
    try { return JSON.parse(localStorage.getItem("bc.calendar.others") ?? "[]") as string[]; } catch { return []; }
  });
  const toggle = (id: string) => setShownState((all) => {
    const next = all.includes(id) ? all.filter((o) => o !== id) : [...all, id];
    localStorage.setItem("bc.calendar.others", JSON.stringify(next));
    return next;
  });
  // Calendars I added by person (T-558): anyone whose calendar is open to the organisation, kept on this device.
  const [added, setAddedState] = useState<SharedCalendar[]>(() => {
    try { return JSON.parse(localStorage.getItem("bc.calendar.added") ?? "[]") as SharedCalendar[]; } catch { return []; }
  });
  const [query, setQuery] = useState("");
  const [notShared, setNotShared] = useState<string | null>(null);
  const all = [...(shared.data ?? []), ...added.filter((a) => !(shared.data ?? []).some((c) => c.userId === a.userId))];
  const found = usePeopleSearch(query).filter((p) => !all.some((c) => c.userId === p.userId));
  const add = (userId: string, name: string) => {
    setQuery("");
    setNotShared(null);
    void calendarsApi.get(userId).then((calendar) => {
      setAddedState((list) => { const next = [...list.filter((c) => c.userId !== userId), calendar]; localStorage.setItem("bc.calendar.added", JSON.stringify(next)); return next; });
      setShownState((list) => { const next = [...list.filter((o) => o !== userId), userId]; localStorage.setItem("bc.calendar.others", JSON.stringify(next)); return next; });
    }).catch(() => setNotShared(name));
  };
  const remove = (userId: string) => setAddedState((list) => {
    const next = list.filter((c) => c.userId !== userId);
    localStorage.setItem("bc.calendar.added", JSON.stringify(next));
    return next;
  });
  // "in the order they were selected"
  const calendars = all.filter((c) => shown.includes(c.userId)).sort((a, b) => shown.indexOf(a.userId) - shown.indexOf(b.userId));
  const toneOf = (userId: string) => TONES[Math.max(0, all.findIndex((c) => c.userId === userId)) % TONES.length]!;
  // Calendar groups (T-559; Microsoft Support "View multiple calendars in Microsoft Teams", read 2026-12-15): "New calendar group",
  // "Move to" a group, delete it; "People can only belong to one calendar group at a time." Kept on this device.
  const [groups, setGroupsState] = useState<CalendarGroup[]>(() => {
    try { return (JSON.parse(localStorage.getItem("bc.calendar.groups") ?? "[]") as CalendarGroup[]).filter((g) => g && typeof g.name === "string"); } catch { return []; }
  });
  const keepGroups = (next: CalendarGroup[]) => { setGroupsState(next); localStorage.setItem("bc.calendar.groups", JSON.stringify(next)); };
  const [groupName, setGroupName] = useState("");
  const newGroup = () => {
    const name = groupName.trim();
    if (!name || groups.some((g) => g.name === name)) return;
    keepGroups([...groups, { name, members: [] }]);
    setGroupName("");
  };
  const moveTo = (userId: string, name: string) =>
    keepGroups(groups.map((g) => ({ ...g, members: g.name === name ? [...g.members.filter((m) => m !== userId), userId] : g.members.filter((m) => m !== userId) })));
  const groupOf = (userId: string) => groups.find((g) => g.members.includes(userId))?.name ?? "";
  const toggleGroup = (group: CalendarGroup, on: boolean) => setShownState((list) => {
    const members = group.members.filter((m) => all.some((c) => c.userId === m));
    const next = on ? [...list.filter((o) => !members.includes(o)), ...members] : list.filter((o) => !members.includes(o));
    localStorage.setItem("bc.calendar.others", JSON.stringify(next));
    return next;
  });
  const entry = (c: SharedCalendar) => <span key={c.userId}><label><input type="checkbox" checked={shown.includes(c.userId)} onChange={() => toggle(c.userId)} />
    <i className={`bc-calendar-tone bc-cat-${toneOf(c.userId)}`} aria-hidden="true" />{c.displayName}</label>
    {groups.length > 0 && <select aria-label={t("calendar.moveTo", { name: c.displayName })} value={groupOf(c.userId)} onChange={(e) => moveTo(c.userId, e.target.value)}>
      <option value="">{t("calendar.noGroup")}</option>
      {groups.map((g) => <option key={g.name} value={g.name}>{g.name}</option>)}
    </select>}
    {added.some((a) => a.userId === c.userId) && !(shared.data ?? []).some((s) => s.userId === c.userId) &&
      <button type="button" aria-label={t("calendar.removeCalendar", { name: c.displayName })} onClick={() => remove(c.userId)}>×</button>}
  </span>;
  const events = useQueries({ queries: calendars.map((c) => ({
    queryKey: ["calendars", c.userId, from.toISOString(), to.toISOString()], queryFn: () => calendarsApi.events(c.userId, from, to) })) });
  const time = dateTimeFormat(i18n.language, { hour: "2-digit", minute: "2-digit", timeZone });
  // Split or combined (T-561; Microsoft Support "View multiple calendars in Microsoft Teams", read 2026-12-15): "In split view, each
  // calendar appears side-by-side"; "In combined view, meetings and events from each calendar will be integrated in one calendar view";
  // "The calendars will appear in split view automatically."
  const [split, setSplit] = useState(() => localStorage.getItem("bc.calendar.split") !== "0");
  const setSplitView = (on: boolean) => { setSplit(on); localStorage.setItem("bc.calendar.split", on ? "1" : "0"); };
  const report = useRef(onShown);
  report.current = onShown;
  const version = `${split}|${calendars.map((c, index) => `${c.userId}:${toneOf(c.userId)}:${events[index]?.dataUpdatedAt ?? 0}`).join(",")}|${from.getTime()}`;
  useEffect(() => {
    report.current?.(calendars.map((c, index) => ({ userId: c.userId, displayName: c.displayName, tone: toneOf(c.userId), events: events[index]?.data ?? [] })), split);
    // What is shown is all in the version.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [version]);
  const row = (c: SharedCalendar, e: SharedEvent, named: boolean) => {
    const mayEdit = c.access === "edit" || c.access === "delegate";
    return <li key={eventKey(c.userId, e)}>
      <span>{e.allDay ? spanText(e, timeZone, i18n.language, t) : `${time.format(new Date(e.startAt))}–${time.format(new Date(e.endAt))}`}</span>{" "}
      <strong>{e.title ?? t("calendar.otherBusy")}</strong>
      {named && <em> {c.displayName}</em>}
      {e.location && <span> · {e.location}</span>}
      {e.attendees && e.attendees.length > 0 && <span> · {e.attendees.join(", ")}</span>}
      {mayEdit && e.meetingId && e.ownerOrganizes && <button type="button" onClick={() => startEdit(c.userId, e)}>{t("calendar.editFor", { name: c.displayName })}</button>}
      {mayEdit && e.meetingId && e.ownerOrganizes && <button type="button" onClick={() => {
        if (window.confirm(t("meeting.confirmCancel", { title: e.title ?? "" }))) void calendarsApi.cancelMeeting(c.userId, e.meetingId!).then(reload).catch(() => undefined);
      }}>{t("calendar.cancelFor", { name: c.displayName })}</button>}
      {c.access === "delegate" && e.meetingId && !e.ownerOrganizes && [MeetingResponse.Accepted, MeetingResponse.Tentative, MeetingResponse.Declined].map((r) =>
        <button key={r} type="button" aria-pressed={e.ownerResponse === r}
          aria-label={t("calendar.answerFor", { answer: t(`meeting.response${r}`), name: c.displayName, title: e.title ?? "" })}
          onClick={() => void calendarsApi.respond(c.userId, e.meetingId!, r).then(reload).catch(() => undefined)}>{t(`meeting.response${r}`)}</button>)}
    </li>;
  };
  const mayAdd = (c: SharedCalendar) => c.access === "edit" || c.access === "delegate";
  const editor = editing && <div role="group" aria-label={t("calendar.editEvent")} className="bc-calendar-edit-event">
      <label>{t("meeting.title")}<input value={editing.title} maxLength={256} onChange={(e) => setEditing({ ...editing, title: e.target.value })} /></label>
      <label>{t("meeting.date")}<input type="date" value={editing.date} onChange={(e) => setEditing({ ...editing, date: e.target.value })} /></label>
      {!editing.wholeDaysIn && <label>{t("meeting.time")}<input type="time" value={editing.time} onChange={(e) => setEditing({ ...editing, time: e.target.value })} /></label>}
      <label>{t("calendar.eventDetails")}<textarea value={editing.details} maxLength={4000} onChange={(e) => setEditing({ ...editing, details: e.target.value })} /></label>
      {editing.invited.length > 0 && <ul aria-label={t("calendar.invitedPeople")}>{editing.invited.filter((p) => !editing.removed.includes(p.userId)).map((p) =>
        <li key={p.userId}>{p.name}<button type="button" aria-label={t("meeting.remove", { name: p.name })}
          onClick={() => setEditing({ ...editing, removed: [...editing.removed, p.userId] })}>×</button></li>)}</ul>}
      <label>{t("calendar.addPeople")}<input value={personQuery} onChange={(e) => setPersonQuery(e.target.value)} /></label>
      {personFound.length > 0 && <ul className="bc-meeting-found">{personFound.filter((p) => !editing.added.some((a) => a.userId === p.userId)).map((p) =>
        <li key={p.userId}><button type="button" onClick={() => { setEditing({ ...editing, added: [...editing.added, p] }); setPersonQuery(""); }}>{p.displayName}</button></li>)}</ul>}
      {editing.added.length > 0 && <ul aria-label={t("calendar.addPeople")}>{editing.added.map((p) => <li key={p.userId}>{p.displayName}
        <button type="button" aria-label={t("meeting.remove", { name: p.displayName })}
          onClick={() => setEditing({ ...editing, added: editing.added.filter((a) => a.userId !== p.userId) })}>×</button></li>)}</ul>}
      <button type="button" onClick={() => setEditing(null)}>{t("meeting.cancelEdit")}</button>
      <button type="button" className="bc-primary" disabled={!editing.title.trim()} onClick={saveEdit}>{t("calendar.saveEvent")}</button>
    </div>;
  const picked = grid && chosen ? calendars.flatMap((c, index) => (events[index]?.data ?? []).filter((e) => eventKey(c.userId, e) === chosen).map((e) => ({ c, e })))[0] : undefined;
  const plain = all.length === 0 && groups.length === 0;
  return <section className="bc-calendar-others" aria-label={t("calendar.otherCalendars")}>
    {grid ? <Modal className="bc-calendar-form" open={!!editing || !!picked} footer={null} title={editing ? t("calendar.editEvent") : picked?.c.displayName}
      onCancel={() => { setEditing(null); onChosen?.(null); }}>
      {editor || (picked && <ul className="bc-calendar-combined bc-calendar-picked">{row(picked.c, picked.e, false)}</ul>)}
    </Modal> : editor}
    {creatingFor && day && <NewMeetingDialog day={day} timeZone={timeZone} owner={{ userId: creatingFor.userId, name: creatingFor.displayName }}
      onClose={() => setCreatingFor(null)} onCreated={reload} />}
    {!plain && <h2>{t("calendar.otherCalendars")}</h2>}
    {!plain && <div role="group" aria-label={t("calendar.otherCalendars")}>
      {all.filter((c) => !groupOf(c.userId)).map(entry)}
    </div>}
    {groups.map((g) => {
      const members = all.filter((c) => g.members.includes(c.userId));
      return <div key={g.name} role="group" aria-label={g.name} className="bc-calendar-group">
        <label><input type="checkbox" checked={members.length > 0 && members.every((c) => shown.includes(c.userId))}
          onChange={(e) => toggleGroup(g, e.target.checked)} /><strong>{g.name}</strong></label>
        <button type="button" aria-label={t("calendar.deleteGroup", { name: g.name })} onClick={() => keepGroups(groups.filter((o) => o.name !== g.name))}>×</button>
        {members.map(entry)}
      </div>;
    })}
    <details className="bc-calendar-others-add"><summary>{t("calendar.manageOthers")}</summary>
    <label>{t("calendar.newGroup")}<input value={groupName} maxLength={40} onChange={(e) => setGroupName(e.target.value)}
      onKeyDown={(e) => { if (e.key === "Enter") newGroup(); }} /></label>
    <button type="button" disabled={!groupName.trim()} onClick={newGroup}>{t("calendar.createGroup")}</button>
    <label>{t("calendar.addCalendar")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
    {found.length > 0 && <ul>{found.slice(0, 8).map((p) => <li key={p.userId}>
      <button type="button" onClick={() => add(p.userId, p.displayName)}>{t("calendar.addPerson", { name: p.displayName })}</button></li>)}</ul>}
    {notShared && <p role="alert">{t("calendar.notShared", { name: notShared })}</p>}
    </details>
    {calendars.length > 0 && <label><input type="checkbox" checked={split} onChange={(e) => setSplitView(e.target.checked)} />{t("calendar.splitView")}</label>}
    {grid ? calendars.filter(mayAdd).map((c) =>
      <button key={c.userId} type="button" onClick={() => setCreatingFor(c)}>{t("calendar.newEventFor", { name: c.displayName })}</button>) : split ? calendars.map((c, index) => {
      const day = (events[index]?.data ?? []).filter(onDay);
      return <div key={c.userId} className="bc-calendar-other">
        <h3>{c.displayName}</h3>
        {mayAdd(c) && day && <button type="button" onClick={() => setCreatingFor(c)}>{t("calendar.newEventFor", { name: c.displayName })}</button>}
        {day.length === 0 ? <p>{t("calendar.otherFree")}</p> : <ul>{day.map((e) => row(c, e, false))}</ul>}
      </div>;
    }) : calendars.length > 0 && <ul className="bc-calendar-combined" aria-label={t("calendar.combined")}>
      {[...(mine ?? []).map((m) => ({ at: m.startAt, node: <li key={`me|${m.startAt}|${m.title}`}>
          <span>{m.allDay ? spanText(m, timeZone, i18n.language, t) : `${time.format(new Date(m.startAt))}–${time.format(new Date(m.endAt))}`}</span>{" "}<strong>{m.title}</strong> <em>{t("calendar.mine")}</em></li> })),
        ...calendars.flatMap((c, index) => (events[index]?.data ?? []).filter(onDay).map((e) => ({ at: e.startAt, node: row(c, e, true) })))]
        .sort((a, b) => a.at.localeCompare(b.at)).map((item) => item.node)}
    </ul>}
  </section>;
}

/** Plain text as the paragraph of a meeting description. */
function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
