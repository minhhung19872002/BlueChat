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
import { civilDayOf, clockValue, offeredStart } from "./calendarDates";
import { RepeatForm } from "./RepeatForm";
import { cadenceRule, customFrom, describeRepeat, firstDayOf, REPEATS, withEnd, type Cadence, type RepeatEnd } from "./repeat";
import { Scheduler } from "./Scheduler";
import { bookChosenRoom, formSpan, useRoomChoice } from "./RoomChoice";
import { useWhen, wallTime, WhenFields } from "./WhenFields";
import { useAgenda } from "./AgendaField";
import { daysOf, lengthInDays } from "./wholeDays";
import { MeetingJoinFacts } from "./MeetingJoinInfo";
import "./CalendarWorkspace.css";

interface Invitee { key: string; label: string; userId?: string; email?: string; required: boolean;
  /** Invited to this occurrence of the series alone (T-960), and whether to all of it from now on. */
  only?: string[]; wholeSeries?: boolean }

const asInput = (i: Invitee) => ({ ...(i.userId ? { userId: i.userId } : { email: i.email }), required: i.required, ...(i.wholeSeries ? { wholeSeries: true } : {}) });

/**
 * A new meeting (T-140): title, day and time in the person's time zone, length, people from the organisation or by
 * e-mail (required or optional), details. Once created, its join code and passcode are shown (the passcode only now).
 */
/** A meeting's details as plain text, for the form's details box. */
function plainText(html: string | null): string {
  if (!html) return "";
  return (new DOMParser().parseFromString(html, "text/html").body.textContent ?? "").trim();
}

export function NewMeetingDialog({ day, startMinute, timeZone, onClose, onCreated, initialChannel = "", owner, from, edit, following }: {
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
   * One occurrence of it (T-960) has its own time, title and details, and people can be added to it or taken off it (T-1013) alone; the others are the series'.
   */
  edit?: Meeting;
  /** Scheduled on someone else's calendar I may edit (T-560): theirs, without a room; in one of my channels the owner is in too (T-833). */
  owner?: { userId: string; name: string };
  /** With edit, a series from this occurrence on (T-1009): it and all after it are changed, those before stay. */
  following?: string;
  /** "teamId/channelId": scheduled from that channel's calendar (T-547). */
  initialChannel?: string;
}) {
  const { t, i18n } = useTranslation();
  const source = edit ?? from;
  const [title, setTitle] = useState(source?.title ?? "");
  // "selecting Category at the top of the scheduling form" (T-727): my own categories, set once the meeting exists.
  const [categories, setCategories] = useState<string[]>([]);
  const when = useWhen({
    date: (source ? daysOf(source, timeZone).first : day).toISOString().slice(0, 10),
    time: source && !source.allDay ? wallTime(new Date(source.startAt), timeZone) : clockValue(startMinute ?? offeredStart(day, 9 * 60, timeZone)),
    minutes: source && !source.allDay ? Math.max(1, Math.round((new Date(source.endAt).getTime() - new Date(source.startAt).getTime()) / 60_000)) : 30,
    start: edit?.allDay ? undefined : edit?.startAt,
    ...(source?.allDay ? { days: lengthInDays(daysOf(source, timeZone).first, daysOf(source, timeZone).last) } : {}),
    ...(edit?.allDay ? { zone: edit.timeZone } : {}),
  }, timeZone);
  const { date } = when;
  // For who and what is free then: whole days from midnight.
  const [time, minutes] = when.allDay ? ["00:00", when.lastDate ? lengthInDays(new Date(`${date}T00:00:00Z`), new Date(`${when.lastDate}T00:00:00Z`)) * 1440 : 1440] : [when.time, when.minutes];
  const one = edit?.recurrence ? edit.occurrenceStart ?? null : null;
  const series = !!edit?.recurrence && !one;
  const [repeat, setRepeat] = useState(series ? "keep" : "none");
  const [end, setEnd] = useState<RepeatEnd>({ kind: "count", count: 10 });
  const [cadence, setCadence] = useState<Cadence>({ unit: "WEEKLY", every: 1, days: null });
  // The rule the series has, in words; under the list too, where a phone has room for a long one.
  const kept = series ? describeRepeat(edit!.recurrence!, civilDayOf(new Date(edit!.startAt), edit!.timeZone), edit!.timeZone, t, i18n.language) : "";
  // The pattern chosen here (T-979), its first day (the day chosen may not be one of its weekdays) and whether it ends before that.
  const repeats = repeat !== "none" && repeat !== "keep";
  const chosenDay = new Date(`${date}T00:00:00Z`);
  const pattern = !repeats || !date ? null : repeat === "custom" ? cadenceRule(cadence, chosenDay) : REPEATS[repeat]!(chosenDay);
  const firstDay = pattern ? firstDayOf(pattern, chosenDay).toISOString().slice(0, 10) : date;
  const neverMeets = repeats && end.kind === "until" && !(end.day >= firstDay);
  const rule = neverMeets ? null : withEnd(pattern, end, timeZone);
  const [details, setDetails] = useState(() => plainText(source?.descriptionHtml ?? null));
  // Where people meet (T-1006): the series' own, so not asked for one occurrence.
  const [location, setLocation] = useState(source?.location ?? "");
  const [invitees, setInvitees] = useState<Invitee[]>(() => (source?.invitees ?? []).filter((i) => i.userId || i.email).map((i) => ({
    key: i.userId ?? i.email!, label: i.displayName ?? i.email ?? "", userId: i.userId ?? undefined, email: i.userId ? undefined : i.email ?? undefined, required: i.required,
    ...(edit && i.onlyOccurrence ? { only: [i.onlyOccurrence, ...i.alsoOccurrences ?? []] } : {}) })));
  // For one occurrence, only who is added to it and who is taken off it (T-1013) go with the change.
  const [before] = useState<Invitee[]>(one ? invitees : []);
  const fixed = new Set(before.map((i) => i.key));
  const added = invitees.filter((i) => !fixed.has(i.key));
  const removed = before.filter((i) => !invitees.some((x) => x.key === i.key));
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
  // "Send personal invites" (T-1027): without it, the channel's post alone tells its people.
  const [inviteChannel, setInviteChannel] = useState(false);
  const channels = (teams.data ?? []).filter((team) => !team.archived).flatMap((team) => team.channels
    .filter((c) => c.type !== ChannelType.Private).map((c) => ({ key: `${team.id}/${c.id}`, label: `${team.name} › ${c.name}` })));
  // The meeting policy (BUG-134): without private scheduling a meeting goes in a channel; without channel scheduling, in none.
  const privateAllowed = useSession((s) => s.me?.scheduleMeetings) !== false;
  const channelAllowed = useSession((s) => s.me?.scheduleChannelMeetings) !== false;
  // The scheduler (T-347): me and the people of my organisation invited, once someone is.
  const myId = useSession((s) => s.me?.userId);
  const invitedPeople = invitees.filter((i) => i.userId).map((i) => ({ userId: i.userId!, label: i.label }));
  const schedulerPeople = invitedPeople.length === 0 ? [] : [...(myId ? [{ userId: myId, label: t("chat.you"), self: true }] : []), ...invitedPeople];
  useEffect(() => {
    // For someone else's calendar their policy applies, which the server checks as them.
    if (!owner && !privateAllowed && !channel && channels[0]) setChannel(channels[0].key);
  }, [owner, privateAllowed, channel, channels]);
  const [query, setQuery] = useState("");
  const [found, setFound] = useState<{ userId: string; displayName: string }[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [created, setCreated] = useState<{ meeting: Meeting; passcode: string; link: string } | null>(null);
  // A room of the organisation (T-511, T-513): each shows whether it is free at the chosen time, before the meeting is sent.
  const span = formSpan(firstDay, time, minutes, timeZone);
  const roomChoice = useRoomChoice(span.from, span.to, invitees.length + 1);
  const room = roomChoice.room;

  useEffect(() => {
    if (query.trim().length < 2 || query.includes("@")) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void api.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);

  // The agenda (T-991) is the whole meeting's, so one occurrence has none of its own; a policy without shared notes (T-616) offers none.
  const notesAllowed = useSession((s) => s.me?.sharedNotes) !== false;
  const agenda = useAgenda(edit);
  // A template that hides attendee names: only the organiser may be named on a page everybody reads.
  const named = [...(owner ? [{ id: owner.userId, label: owner.name }] : []),
    ...(chosenTemplate?.values.hideAttendeeNames === true ? [] : invitedPeople.map((person) => ({ id: person.userId, label: person.label })))];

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
    try {
      const span = when.span(firstDay);
      if (edit) {
        // Details left as they were keep their formatting.
        const descriptionHtml = details.trim() === plainText(edit.descriptionHtml) ? edit.descriptionHtml : details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null;
        if (one) {
          onCreated(await meetingsApi.editOccurrence(edit.id, one, { title: title.trim(), descriptionHtml: descriptionHtml ?? "", ...(location.trim() !== (edit.location ?? "") ? { location: location.trim() } : {}),
            ...span, ...(added.length > 0 ? { invitees: added.map(asInput) } : {}), ...(removed.length > 0 ? { removed: removed.map(asInput) } : {}) }));
          onClose();
          return;
        }
        const update = {
          title: title.trim(), descriptionHtml, ...(location.trim() !== (edit.location ?? "") ? { location: location.trim() } : {}), ...span, timeZone: when.zone, ...(when.allDay || edit.allDay ? { allDay: when.allDay } : {}),
          recurrence: repeat === "keep" || !series ? edit.recurrence : rule,
          invitees: invitees.map(asInput),
        };
        onCreated(following ? await meetingsApi.changeFollowing(edit.id, following, update)
          : await agenda.send((change) => meetingsApi.update(edit.id, { ...update, ...change })));
        onClose();
        return;
      }
      const input = {
        title: title.trim(), descriptionHtml: details.trim() ? `<p>${escapeHtml(details.trim())}</p>` : null,
        ...(location.trim() ? { location: location.trim() } : {}),
        ...span, timeZone, ...(when.allDay ? { allDay: true } : {}),
        recurrence: rule,
        invitees: invitees.map(asInput),
        ...(channel ? { teamId: channel.split("/")[0], channelId: channel.split("/")[1], ...(inviteChannel ? { inviteChannel: true } : {}) } : {}),
        ...(template ? { templateId: template } : {}),
        ...(label && !labelLocked ? { labelId: label } : {}),
      };
      const result = await agenda.send((change) => (owner ? calendarsApi.createMeeting(owner.userId, { ...input, ...change }) : meetingsApi.create({ ...input, ...change })));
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
  const dated = !!date && (when.allDay || !!when.time) && !when.problem && !neverMeets;
  const ready = !created && title.trim().length > 0 && dated;
  const canSend = ready && (!!edit || (!roomChoice.busy && !labelMissing));
  const typed = title.trim().length > 0 || details.trim().length > 0 || location.trim().length > 0 || invitees.length > 0 || agenda.changed;
  useSendShortcuts({ active: !created, ready, typed, send: create, onClose, discardPrompt: t("meeting.discardDraft") });

  if (created) {
    return (
      <div className="bc-meeting-dialog" role="dialog" aria-label={t("meeting.created")}>
        <h2>{t("meeting.created")}</h2>
        <p>{created.meeting.title}</p>
        {error && <p role="alert">{error}</p>}
        <MeetingJoinFacts meetingId={created.meeting.id} joinCode={created.meeting.joinCode} passcode={created.passcode} link={created.link} />
        {created.meeting.location && <dl><dt>{t("meeting.location")}</dt><dd>{created.meeting.location}</dd></dl>}
        {created.meeting.roomName && <dl><dt>{t("meeting.room")}</dt><dd>{created.meeting.roomName}</dd></dl>}
        <p className="bc-meeting-hint">{t("meeting.joinInfoLater")}</p>
        <button type="button" onClick={onClose}>{t("meeting.done")}</button>
      </div>
    );
  }

  const heading = t(!edit ? "meeting.new" : following ? "meeting.editFollowing" : series ? "meeting.editSeries" : one ? "meeting.editOne" : "meeting.editTitle");
  return (
    <div className="bc-meeting-dialog" role="dialog" aria-label={heading}>
      <h2>{heading}</h2>
      {one && <p className="bc-meeting-note">{t("meeting.editOneHint")}</p>}
      {series && <p className="bc-meeting-note">{t(following ? "meeting.editFollowingHint" : "meeting.editSeriesHint")}</p>}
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
      <WhenFields when={when} dateLabel={t(series ? "meeting.seriesFrom" : "meeting.date")} dateFixed={repeat === "keep"} kindFixed={!!one} />
      {(!edit || series) && <label>{t("meeting.repeat")}
        <select value={repeat} onChange={(e) => {
          // A series' custom repeat starts from the one it has.
          if (e.target.value === "custom" && edit?.recurrence) {
            const now = customFrom(edit.recurrence, timeZone);
            setCadence(now.cadence);
            setEnd(now.end);
          }
          setRepeat(e.target.value);
        }}>
          {series && <option value="keep">{t("meeting.repeatKeepNamed", { pattern: kept })}</option>}
          {[...Object.keys(REPEATS), "custom"].filter((key) => !series || key !== "none").map((key) => <option key={key} value={key}>{t(`meeting.repeat_${key}`)}</option>)}
        </select>
      </label>}
      {repeat === "keep" && <p className="bc-meeting-note">{kept}.</p>}
      {repeats && <RepeatForm custom={repeat === "custom"} cadence={cadence} onCadence={setCadence} end={end} onEnd={setEnd} date={date} firstDay={firstDay}
        rule={rule} neverMeets={neverMeets} timeZone={timeZone} />}
      <p className="bc-meeting-hint">{t("calendar.timeZone", { zone: timeZone })}</p>
      <label>{t(one ? "meeting.addToOne" : "meeting.people")}
        <input value={query} placeholder={t("meeting.peopleHint")} onChange={(e) => setQuery(e.target.value)} />
      </label>
      {(found.length > 0 || isEmail) && <ul className="bc-meeting-found">
        {found.filter((p) => !invitees.some((i) => i.userId === p.userId)).map((p) => (
          <li key={p.userId}><button type="button" onClick={() => add({ key: p.userId, label: p.displayName, userId: p.userId, required: true })}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>
        ))}
        {isEmail && <li><button type="button" onClick={() => add({ key: email.toLowerCase(), label: email, email, required: true })}>{t("meeting.inviteEmail", { email })}</button></li>}
      </ul>}
      {invitees.length > 0 && <ul className="bc-meeting-invitees" aria-label={t("meeting.people")}>
        {invitees.map((i) => (
          <li key={i.key}>
            <span>{i.label}{!one && i.only && !i.wholeSeries && ` · ${t("meeting.onlyOccurrence", { day: i.only.map((day) => new Date(day).toLocaleDateString(i18n.language, { timeZone })).join(", ") })}`}</span>
            {!one && i.only && <label><input type="checkbox" checked={!!i.wholeSeries} onChange={(e) => setInvitees((list) => list.map((x) => x.key === i.key ? { ...x, wholeSeries: e.target.checked } : x))} />{t("meeting.inviteWholeSeries")}</label>}
            {!fixed.has(i.key) && <label><input type="checkbox" checked={i.required} onChange={(e) => setInvitees((list) => list.map((x) => x.key === i.key ? { ...x, required: e.target.checked } : x))} />{t("meeting.required")}</label>}
            <button type="button" aria-label={t("meeting.remove", { name: i.label })} onClick={() => setInvitees((list) => list.filter((x) => x.key !== i.key))}>×</button>
          </li>
        ))}
      </ul>}
      {!when.allDay && <Scheduler date={firstDay} timeZone={timeZone} time={time} minutes={minutes} onPick={(picked) => when.move({ time: picked })}
        people={schedulerPeople} outside={invitees.filter((i) => !i.userId).map((i) => i.label)} repeats={repeats || repeat === "keep"} except={edit?.id} />}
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
      {/* Microsoft Support "Channel meetings in Microsoft Teams", read 2026-12-28: "turn on the Send personal invites toggle". */}
      {channel && !edit && <label><input type="checkbox" checked={inviteChannel} aria-describedby="bc-invite-channel"
        onChange={(e) => setInviteChannel(e.target.checked)} /> {t("meeting.inviteChannel")}</label>}
      {channel && !edit && <p id="bc-invite-channel" className="bc-meeting-hint">{t("meeting.inviteChannelHint")}</p>}
      <label>{t("meeting.location")}<input value={location} maxLength={256} title={t("meeting.locationHint")} onChange={(e) => setLocation(e.target.value)} /></label>
      <label>{t("meeting.details")}<textarea value={details} maxLength={4000} onChange={(e) => setDetails(e.target.value)} /></label>
      {!one && !following && (owner || notesAllowed) && agenda.field(named, invitees.some((i) => !i.userId), () => { if (canSend) void create(); })}
      {error && <p role="alert">{error}</p>}
      <div className="bc-meeting-actions">
        <button type="button" onClick={onClose}>{t("meeting.cancelEdit")}</button>
        <button type="button" className="bc-primary" disabled={!canSend} title="Ctrl+S" onClick={() => void create()}>{edit ? t("meeting.sendUpdate") : t("meeting.send")}</button>
      </div>
    </div>
  );
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\n/g, "<br>");
}
