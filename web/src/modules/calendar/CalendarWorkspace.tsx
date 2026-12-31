import { MoreOutlined, CalendarOutlined, DownOutlined, LeftOutlined, PlusOutlined, RightOutlined, UpOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Children, useState, useEffect, useRef, useSyncExternalStore, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router-dom";
import { dateTimeFormat } from "../../dateFormats";
import { useCalls } from "../../media/CallProvider";
import { myWorkDays, watchMyPresence } from "../../presence/myPresence";
import { MEETING_CATEGORIES, MeetingResponse, meetingsApi, type Meeting, recapMeeting } from "../../api/meetings";
import { desksApi } from "../../api/desks";
import { holidaysApi, holidaysOn } from "../../api/holidays";
import { localeWeekStart } from "../../format";
import { describeRepeat } from "./repeat";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { addDays, civilDayOf, civilToday, isWorkday, sameDay, startOfWeek, zonedInstant, addMonths, monthGrid, clockValue, minuteOfDay } from "./calendarDates";
import { MeetingOptionsDialog } from "./MeetingOptionsDialog";
import { BreakoutPanel } from "../../media/BreakoutPanel";
import { ForwardMeetingDialog } from "./ForwardMeetingDialog";
import { AttendanceDialog } from "./AttendanceDialog";
import { MeetingNotesDialog } from "./MeetingNotesDialog";
import { EventQaSheet } from "./EventQaSheet";
import { RecapDialog } from "./RecapDialog";
import { RecapsDialog } from "./RecapsDialog";
import { RequestRecapAccess } from "./RequestRecapAccess";
import { CopyMeetingLink } from "./CopyMeetingLink";
import { MeetingJoinInfoButton } from "./MeetingJoinInfo";
import { MeetingDetails } from "./MeetingDetails";
import { ProposedTimes, ProposeTime } from "./ProposedTimes";
import { DeskDialog } from "./DeskDialog";
import { NewMeetingDialog } from "./NewMeetingDialog";
import { MeetNowDialog } from "./MeetNowDialog";
import { JoinByIdDialog } from "./JoinByIdDialog";
import { MeetingRoomCheckIn } from "./RoomCheckIn";
import { MeetingRoomPicker } from "./MeetingRoomPicker";
import { NewWebinarDialog } from "../webinars/NewWebinarDialog";
import { RegistrationsDialog } from "../webinars/RegistrationsDialog";
import { TownHallPresentersDialog } from "../webinars/TownHallPresentersDialog";
import { EventThemingDialog } from "../webinars/EventThemingDialog";
import { NewTownHallDialog } from "../webinars/NewTownHallDialog";
import { townHallsApi } from "../../api/townhalls";
import { searchApi } from "../../api/search";

/** The server's number for a webinar meeting (docs/00 D60). */
const WEBINAR = 4;
/** ... and for a town hall (docs/00 D61). */
const TOWN_HALL = 5;

const EVENT_KINDS = ["meeting", "channel", "webinar", "townHall"] as const;
type EventKind = (typeof EVENT_KINDS)[number];
const eventKind = (m: Meeting): EventKind => m.type === WEBINAR ? "webinar" : m.type === TOWN_HALL ? "townHall" : m.channelId ? "channel" : "meeting";
/** "Show as" values in the server's order (T-349). */
const SHOW_AS = ["busy", "free", "tentative", "outOfOffice"];
import "./CalendarWorkspace.css";
import { eventKey, OtherCalendars, ShareCalendarDialog, type ShownCalendar } from "./SharedCalendars";
import { MiniMonth } from "./MiniMonth";
import { MonthView } from "./MonthView";
import { useNarrow } from "../../layout/useNarrow";
import { daysOf, spanText, type Spanned } from "./wholeDays";
import { DEFAULT_REMINDER, REMINDERS } from "../../notify/reminderTimes";
import { DayTimeline, TIME_SCALES, type OtherBlock, type TimeScale } from "./DayTimeline";
import { PrintCalendarDialog } from "./PrintCalendarDialog";
import { ExternalMeetingsSection } from "./ExternalMeetings";
import { PersonalTemplatesDialog } from "./PersonalTemplates";

/**
 * The Calendar screen (spec §9.2, T-145): a week in the person's time zone and first weekday, the meetings they organise
 * or are invited to on the chosen day — answer, cancel (organiser), open the meeting's chat — and a new meeting.
 */
type CalendarView = "day" | "workweek" | "week" | "month" | "days";
interface SavedView { name: string; view: CalendarView; dayCount: number; hiddenKinds: EventKind[]; showDeclined: boolean }

/** Calendars side by side, each under its owner's name (T-958); scrolling one up or down scrolls them all. One alone stands as it is. */
function SideBySide({ names, children }: { names: string[]; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null);
  if (names.length === 0) return <>{children}</>;
  return <div ref={box} className="bc-calendar-beside" onScrollCapture={(event) => {
    const from = event.target as HTMLElement;
    if (!from.classList.contains("bc-calendar-timeline")) return;
    for (const other of box.current!.querySelectorAll<HTMLElement>(".bc-calendar-timeline")) if (other !== from && other.scrollTop !== from.scrollTop) other.scrollTop = from.scrollTop;
  }}>{Children.toArray(children).map((grid, index) => <div key={index}><h3>{names[index]}</h3>{grid}</div>)}</div>;
}

export function CalendarWorkspace() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const calls = useCalls();
  const me = useSession((s) => s.me?.userId);
  // Guests do not schedule meetings (docs/00 D65).
  const isGuest = useSession((s) => s.me?.isGuest) ?? false;
  const timeZone = useSession((s) => s.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const usualReminder = useSession((s) => s.settings.meetingReminder) ?? DEFAULT_REMINDER;
  const configuredWeekStart = useSession((s) => s.settings.weekStart);
  const today = civilToday(new Date(), timeZone);
  const [selection, setSelection] = useState(() => civilToday(new Date(), timeZone));
  /** Week (the default), work week (the days I work, T-361) or month (T-145), kept on this device. */
  const [view, setViewState] = useState<CalendarView>(() => {
    const kept = localStorage.getItem("bc.calendar.view");
    return kept === "day" || kept === "workweek" || kept === "month" || kept === "days" ? kept : "week";
  });
  const setView = (next: CalendarView) => { setViewState(next); localStorage.setItem("bc.calendar.view", next); };
  // The navigation pane with a mini month (T-778), shown or hidden on this device.
  const [navPane, setNavPaneState] = useState(() => localStorage.getItem("bc.calendar.navPane") === "1");
  // The organisation's holidays (T-857), shown unless I turn the calendar off in the navigation pane.
  const [showHolidays, setShowHolidaysState] = useState(() => localStorage.getItem("bc.calendar.holidays") !== "0");
  const setShowHolidays = (on: boolean) => { setShowHolidaysState(on); localStorage.setItem("bc.calendar.holidays", on ? "1" : "0"); };
  const holidays = useQuery({ queryKey: ["holidays"], queryFn: holidaysApi.list, staleTime: 3_600_000, enabled: showHolidays });
  const holidaysOf = (day: Date) => showHolidays ? holidaysOn(holidays.data, day) : [];
  // My desk reservations (T-1047), shown with the day as holidays are, unless I hide them.
  const [reservingDesk, setReservingDesk] = useState(false);
  const [showDesks, setShowDesksState] = useState(() => localStorage.getItem("bc.calendar.desks") !== "0");
  const setShowDesks = (on: boolean) => { setShowDesksState(on); localStorage.setItem("bc.calendar.desks", on ? "1" : "0"); };
  const setNavPane = (on: boolean) => { setNavPaneState(on); localStorage.setItem("bc.calendar.navPane", on ? "1" : "0"); };
  // A run of two to seven days from a chosen first day (T-398; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read
  // 2026-12-14: "Show 1 day … Show 7 days in the calendar." Alt+1 … Alt+7; "Switch to three-day view." Alt+3).
  const [dayCount, setDayCountState] = useState(() => Math.min(7, Math.max(2, Number(localStorage.getItem("bc.calendar.days")) || 3)));
  const [daysStart, setDaysStart] = useState(selection);
  const showDays = (count: number) => {
    if (count <= 1) { setView("day"); return; }
    setDayCountState(count);
    localStorage.setItem("bc.calendar.days", String(count));
    setDaysStart(selection);
    setView("days");
  };
  useEffect(() => {
    if (view === "days" && (selection < daysStart || selection >= addDays(daysStart, dayCount))) setDaysStart(selection);
  }, [view, selection, daysStart, dayCount]);
  // The work week has only the days I work: another day chosen there moves on to the next one of them, and back once my work days, read after
  // this page opened, turn out to have it.
  const workDays = useSyncExternalStore(watchMyPresence, myWorkDays);
  const moved = useRef<{ from: Date; to: Date } | null>(null);
  useEffect(() => {
    if (view !== "workweek") return;
    const back = moved.current;
    if (back && isWorkday(back.from, workDays)) {
      moved.current = null;
      if (sameDay(selection, back.to)) { setSelection(back.from); return; }
    }
    if (isWorkday(selection, workDays)) return;
    let to = addDays(selection, 1);
    while (!isWorkday(to, workDays)) to = addDays(to, 1);
    moved.current = { from: selection, to };
    setSelection(to);
  }, [selection, view, workDays]);
  // "Your templates" (T-753).
  const [managingTemplates, setManagingTemplates] = useState(false);
  const [creating, setCreating] = useState(false);
  // "Duplicate event" (T-795): a new meeting from this one.
  const [duplicating, setDuplicating] = useState<Meeting | null>(null);
  // "Send update" (T-796): editing one of my one-off meetings, or a meeting dragged to a new time waiting to be sent.
  const [editing, setEditing] = useState<Meeting | null>(null);
  // The occurrence from which the series being edited is changed (T-1009).
  const [editingFrom, setEditingFrom] = useState<string>();
  const [dragged, setDragged] = useState<{ meeting: Meeting; start: Date; end: Date; busy: string[] | null } | null>(null);
  // The meeting and events policies decide which kinds I may schedule (BUG-134).
  const policy = useSession((s) => s.me);
  const [creatingWebinar, setCreatingWebinar] = useState(false);
  const [creatingTownHall, setCreatingTownHall] = useState(false);
  const [meetingNow, setMeetingNow] = useState(false);
  const [joiningById, setJoiningById] = useState(false);
  // "Schedule a meeting." Alt+N (T-393; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14).
  const maySchedule = !isGuest && (policy?.scheduleMeetings !== false || policy?.scheduleChannelMeetings !== false);
  useEffect(() => {
    if (!maySchedule) return;
    const onKey = (event: KeyboardEvent) => {
      // "Create a meeting request." Ctrl+Shift+Q too (T-459, same page).
      const altN = event.code === "KeyN" && event.altKey && !event.shiftKey && !event.ctrlKey;
      const ctrlShiftQ = event.code === "KeyQ" && event.ctrlKey && event.shiftKey && !event.altKey;
      if ((!altN && !ctrlShiftQ) || event.metaKey) return;
      event.preventDefault();
      setCreating(true);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [maySchedule]);
  const [presentersOf, setPresentersOf] = useState<Meeting | null>(null);
  const [registrationsOf, setRegistrationsOf] = useState<Meeting | null>(null);
  const [themingOf, setThemingOf] = useState<Meeting | null>(null);
  const [optionsOf, setOptionsOf] = useState<Meeting | null>(null);
  // Breakout rooms set up before the meeting (T-715).
  const [breakoutsOf, setBreakoutsOf] = useState<Meeting | null>(null);
  const [forwarding, setForwarding] = useState<Meeting | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [attendanceOf, setAttendanceOf] = useState<Meeting | null>(null);
  const [recapOf, setRecapOf] = useState<Meeting | null>(null);
  const [qaOf, setQaOf] = useState<Meeting | null>(null);
  const [notesOf, setNotesOf] = useState<Meeting | null>(null);
  // My past meetings and their recaps (T-346).
  const [recapsOpen, setRecapsOpen] = useState(false);
  // A recap's link (T-878): /calendar?recap=<meeting> opens it; someone the meeting does not let in is told so.
  const [searchParams, setSearchParams] = useSearchParams();
  // The recap a link could not open (T-882): I may ask for it.
  const [deniedRecap, setDeniedRecap] = useState<string | null>(null);
  const linkedRecap = searchParams.get("recap");
  useEffect(() => {
    if (!linkedRecap) return;
    let live = true;
    // A recap shared with me (T-881) opens without the meeting: built from the recap itself.
    meetingsApi.get(linkedRecap).catch(() => meetingsApi.recap(linkedRecap).then(recapMeeting))
      .then((m) => { if (live) setRecapOf(m); }, () => { if (live) { setNotice(t("recap.noAccess")); setDeniedRecap(linkedRecap); } });
    return () => { live = false; };
  }, [linkedRecap, t]);
  const closeRecap = () => {
    setRecapOf(null);
    if (linkedRecap) setSearchParams((params) => { params.delete("recap"); return params; }, { replace: true });
  };
  // A mention in a meeting's notes (T-982): /calendar?notes=<meeting> opens them.
  const linkedNotes = searchParams.get("notes");
  useEffect(() => {
    if (!linkedNotes) return;
    let live = true;
    meetingsApi.get(linkedNotes).then((m) => { if (live) setNotesOf(m); }, () => { if (live) setNotice(t("meetingNotes.noAccess")); });
    return () => { live = false; };
  }, [linkedNotes, t]);
  const closeNotes = () => {
    setNotesOf(null);
    if (linkedNotes) setSearchParams((params) => { params.delete("notes"); return params; }, { replace: true });
  };
  const [query, setQuery] = useState("");
  const searchBox = useRef<HTMLInputElement>(null);
  const firstDay = configuredWeekStart ?? localeWeekStart(i18n.language);
  const week = startOfWeek(selection, firstDay);
  const format = (date: Date, options: Intl.DateTimeFormatOptions) => dateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(date);
  const fullDate = (date: Date) => format(date, { dateStyle: "full" });
  // How a series repeats, in words (T-979): by the days of its own zone, which is named where they are not the days seen here.
  const repeatOf = (m: Meeting, rule: string) => {
    const at = new Date(m.occurrenceStart ?? m.startAt);
    const day = civilDayOf(at, m.timeZone);
    const pattern = describeRepeat(rule, day, m.timeZone, t, i18n.language);
    return day.getTime() === civilDayOf(at, timeZone).getTime() ? pattern : t("meeting.repeatInZone", { pattern, zone: m.timeZone });
  };

  // The days the week strip shows: all seven, or those I work in the work week.
  const shown = view === "day" ? [selection]
    : view === "days" ? Array.from({ length: dayCount }, (_, index) => addDays(daysStart, index))
    : Array.from({ length: 7 }, (_, index) => addDays(week, index)).filter((day) => view !== "workweek" || isWorkday(day, workDays));
  // How far the arrows move: a day, the run of days, a week or a month.
  const step = (direction: 1 | -1) => {
    if (view === "days") {
      setDaysStart((start) => addDays(start, dayCount * direction));
      setSelection((day) => addDays(day, dayCount * direction));
      return;
    }
    setSelection((day) => view === "month" ? addMonths(day, direction) : addDays(day, view === "day" ? direction : 7 * direction));
  };
  // Moving around the calendar from the keyboard (T-396; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14,
  // "Navigate calendar"): Alt+Shift+1–4 or Ctrl+Alt+1/2/4 the views, Ctrl+Alt+←/→ the period, Alt+↑/↓ a week, Alt+PageUp/PageDown a
  // month, Alt+Shift+Y today, ? the shortcuts. Not while typing.
  const keys = useRef({ step, setView, today, showDays });
  keys.current = { step, setView, today, showDays };
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement | null;
      if (target && (target.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(target.tagName))) return;
      if (event.metaKey) return;
      const { step: move, setView: show, today: now, showDays: days } = keys.current;
      const views: Record<string, CalendarView> = { Digit1: "day", Digit2: "workweek", Digit3: "week", Digit4: "month" };
      const ctrlAltViews: Record<string, CalendarView> = { Digit1: "day", Digit2: "workweek", Digit4: "month" };
      if (event.altKey && event.shiftKey && !event.ctrlKey && views[event.code]) show(views[event.code]!);
      // "Open agenda in Month view." Alt+Shift+5 (T-459): the month, with the chosen day's meetings below it focused.
      else if (event.altKey && event.shiftKey && !event.ctrlKey && event.code === "Digit5") {
        show("month");
        window.setTimeout(() => document.querySelector<HTMLElement>(".bc-calendar-agenda")?.focus(), 0);
      }
      // "Switch to full Week view." Alt+"-" and "Switch to Month view." Alt+"=" (T-459, desktop column).
      else if (event.altKey && !event.ctrlKey && !event.shiftKey && (event.code === "Minus" || event.code === "Equal")) show(event.code === "Minus" ? "week" : "month");
      else if (event.ctrlKey && event.altKey && !event.shiftKey && ctrlAltViews[event.code]) show(ctrlAltViews[event.code]!);
      else if (event.ctrlKey && event.altKey && !event.shiftKey && (event.code === "ArrowLeft" || event.code === "ArrowRight")) move(event.code === "ArrowLeft" ? -1 : 1);
      else if (event.altKey && !event.ctrlKey && !event.shiftKey && (event.code === "ArrowUp" || event.code === "ArrowDown"))
        setSelection((day) => addDays(day, event.code === "ArrowUp" ? -7 : 7));
      else if (event.altKey && !event.ctrlKey && !event.shiftKey && (event.code === "PageUp" || event.code === "PageDown"))
        setSelection((day) => addMonths(day, event.code === "PageUp" ? -1 : 1));
      // "Go to today." Alt+Shift+Y or Home (T-855).
      else if ((event.altKey && event.shiftKey && !event.ctrlKey && event.code === "KeyY")
        || (event.key === "Home" && !event.altKey && !event.ctrlKey && !event.shiftKey)) setSelection(now);
      else if (event.altKey && !event.shiftKey && !event.ctrlKey && /^Digit[1-7]$/.test(event.code)) days(Number(event.code.slice(5)));
      else if (event.key === "?" && !event.ctrlKey && !event.altKey) window.dispatchEvent(new Event("bc:open-shortcuts"));
      // "Print calendar." Ctrl+P (T-400): the print styles keep only the days and meetings shown.
      else if (event.ctrlKey && !event.altKey && !event.shiftKey && event.code === "KeyP") window.print();
      else if (event.altKey && !event.ctrlKey && !event.shiftKey && event.code === "KeyQ") { searchBox.current?.focus(); searchBox.current?.select(); }
      else return;
      event.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  const grid = view === "month" ? monthGrid(selection, firstDay) : view === "days" ? shown : Array.from({ length: 7 }, (_, index) => addDays(week, index));
  // At most six weeks, inside the API's 62-day window.
  const range = { from: zonedInstant(grid[0]!, 0, timeZone), to: zonedInstant(addDays(grid[grid.length - 1]!, 1), 0, timeZone) };
  const key = ["meetings", range.from.toISOString(), range.to.toISOString()] as const;
  const meetings = useQuery({ queryKey: key, queryFn: () => meetingsApi.list(range.from, range.to) });
  // Declined meetings stay off the calendar unless "Show declined events" is on (T-551; Microsoft Support "Chat in Microsoft Teams meetings",
  // read 2026-12-14: "find it in your calendar by turning on Show declined events").
  const [showDeclined, setShowDeclinedState] = useState(() => localStorage.getItem("bc.calendar.declined") === "1");
  const setShowDeclined = (on: boolean) => { setShowDeclinedState(on); localStorage.setItem("bc.calendar.declined", on ? "1" : "0"); };
  // Filter (T-555; Microsoft Support "Customize your calendar in Microsoft Teams", read 2026-12-15): "Deselect specific types of events
  // to remove them from view." The kinds left out are remembered on this device.
  const [hiddenKinds, setHiddenKindsState] = useState<EventKind[]>(() => {
    try { return (JSON.parse(localStorage.getItem("bc.calendar.hiddenKinds") ?? "[]") as EventKind[]).filter((k) => EVENT_KINDS.includes(k)); } catch { return []; }
  });
  const toggleKind = (kind: EventKind) => setHiddenKindsState((all) => {
    const next = all.includes(kind) ? all.filter((k) => k !== kind) : [...all, kind];
    localStorage.setItem("bc.calendar.hiddenKinds", JSON.stringify(next));
    return next;
  });
  const [filterOpen, setFilterOpen] = useState(false);
  const [sharing, setSharing] = useState(false);
  const [printing, setPrinting] = useState(false);
  // The day on a time grid, at a chosen time scale (T-562), kept on this device.
  // On unless turned off, but for a phone, whose width is one readable day (T-957).
  const narrow = useNarrow();
  // The time chosen on the grid for a new meeting.
  const [newAt, setNewAt] = useState<number | undefined>(undefined);
  const [timelineKept, setTimelineState] = useState(() => localStorage.getItem("bc.calendar.timeline"));
  const timeline = timelineKept === null ? !narrow : timelineKept === "1";
  const setTimeline = (on: boolean) => { setTimelineState(on ? "1" : "0"); localStorage.setItem("bc.calendar.timeline", on ? "1" : "0"); };
  const [scale, setScaleState] = useState<TimeScale>(() => {
    const kept = Number(localStorage.getItem("bc.calendar.scale"));
    return (TIME_SCALES as readonly number[]).includes(kept) ? kept as TimeScale : 30;
  });
  const setScale = (next: TimeScale) => { setScaleState(next); localStorage.setItem("bc.calendar.scale", String(next)); };
  // Saved views (T-556; Microsoft Support "Customize your calendar in Microsoft Teams", read 2026-12-15): "Saved views > Save current
  // view", name it, apply it later or delete it. A view keeps the layout, the day count, the filter and declined events, on this device.
  const [savedViews, setSavedViewsState] = useState<SavedView[]>(() => {
    try { return (JSON.parse(localStorage.getItem("bc.calendar.savedViews") ?? "[]") as SavedView[]).filter((v) => v && typeof v.name === "string"); } catch { return []; }
  });
  const keepViews = (next: SavedView[]) => { setSavedViewsState(next); localStorage.setItem("bc.calendar.savedViews", JSON.stringify(next)); };
  const [viewsOpen, setViewsOpen] = useState(false);
  const [controlsMore, setControlsMore] = useState(false);
  const [viewName, setViewName] = useState("");
  const saveView = () => {
    const name = viewName.trim();
    if (!name) return;
    keepViews([...savedViews.filter((v) => v.name !== name), { name, view, dayCount, hiddenKinds, showDeclined }]);
    setViewName("");
  };
  const applyView = (saved: SavedView) => {
    if (saved.view === "days") showDays(saved.dayCount); else setView(saved.view);
    setHiddenKindsState(saved.hiddenKinds.filter((k) => EVENT_KINDS.includes(k)));
    localStorage.setItem("bc.calendar.hiddenKinds", JSON.stringify(saved.hiddenKinds));
    setShowDeclined(saved.showDeclined);
    setViewsOpen(false);
  };
  const listed = (meetings.data ?? []).filter((m) => (showDeclined || m.myResponse !== MeetingResponse.Declined) && !hiddenKinds.includes(eventKind(m)));
  const covers = (e: Spanned, day: Date) => {
    const { first, last } = daysOf(e, timeZone);
    return first.getTime() <= day.getTime() && day.getTime() <= last.getTime();
  };
  // Whole days first (T-1008), then by time.
  const onDay = (day: Date) => listed.filter((m) => covers(m, day)).sort((a, b) => Number(!!b.allDay) - Number(!!a.allDay));
  // Other people's calendars on the grid (T-958; Microsoft Support "View multiple calendars in Microsoft Teams", read 2026-12-25): "In
  // combined view, meetings and events from each calendar will be integrated in one calendar view. Each schedule will appear on the calendar
  // in a different color"; "In split view, each calendar appears side-by-side. Scroll horizontally to view all the selected calendars".
  const [beside, setBeside] = useState<{ calendars: ShownCalendar[]; split: boolean }>({ calendars: [], split: true });
  const [otherOpen, setOtherOpen] = useState<string | null>(null);
  const blocksOf = (calendars: ShownCalendar[]) => (day: Date): OtherBlock[] => calendars.flatMap((c) => c.events.filter((e) => covers(e, day)).map((e) => (
    { key: eventKey(c.userId, e), userId: c.userId, owner: c.displayName, tone: c.tone, title: e.title ?? t("calendar.otherBusy"), startAt: e.startAt, endAt: e.endAt, allDay: e.allDay })));
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["meetings"] });
  const deskSpan = { from: range.from.toISOString(), to: range.to.toISOString() };
  const myDesks = useQuery({ queryKey: ["desk-reservations", deskSpan.from, deskSpan.to], queryFn: () => desksApi.mine(deskSpan.from, deskSpan.to), enabled: !isGuest && showDesks });
  const clockAt = (iso: string) => clockValue(minuteOfDay(new Date(iso), timeZone));
  const dayNotes = (day: Date) => [...holidaysOf(day), ...(showDesks ? myDesks.data ?? [] : [])
    .filter((r) => new Date(r.startAt) < zonedInstant(addDays(day, 1), 0, timeZone) && new Date(r.endAt) > zonedInstant(day, 0, timeZone))
    .map((r) => t("desk.onCalendar", { name: r.deskName, from: clockAt(r.startAt), to: clockAt(r.endAt) }))];
  // An invitation, a new time, an answer or a cancellation shows without leaving the calendar (BUG-199).
  useEffect(() => onEvent((event) => {
    if (event.type === "meeting.changed") void queryClient.invalidateQueries({ queryKey: ["meetings"] });
  }), [queryClient]);
  // A series is answered as a whole unless "Only this occurrence" is ticked on that row (T-552).
  const [onlyOccurrence, setOnlyOccurrence] = useState<Record<string, boolean>>({});
  const rowKey = (m: Meeting) => `${m.id}|${m.occurrenceStart ?? ""}`;
  const [moreOf, setMoreOf] = useState<string | null>(null);
  const over = (m: Meeting) => new Date(m.endAt) < new Date();
  const answer = (m: Meeting, response: number) => void (onlyOccurrence[rowKey(m)] && m.occurrenceStart
    ? meetingsApi.respond(m.id, response, undefined, m.occurrenceStart) : meetingsApi.respond(m.id, response)).then(refresh).catch(() => undefined);
  const cancel = (m: Meeting) => { if (window.confirm(t("meeting.confirmCancel", { title: m.title }))) void meetingsApi.cancel(m.id).then(refresh).catch(() => undefined); };
  // "Remove from calendar" (T-456): an invitee's cancelled meeting, a whole cancelled series too, not one cancelled occurrence (T-457).
  const removable = (m: Meeting) => m.cancelled && !m.occurrenceCancelled && m.organizerId !== me;
  const removeFromCalendar = (m: Meeting) => void meetingsApi.removeFromCalendar(m.id).then(refresh).catch(() => undefined);
  const cancelOne = (m: Meeting) => {
    if (m.occurrenceStart && window.confirm(t("meeting.confirmCancelOne", { title: m.title }))) void meetingsApi.cancelOccurrence(m.id, m.occurrenceStart).then(refresh).catch(() => undefined);
  };
  const cancelFollowing = (m: Meeting) => {
    if (m.occurrenceStart && window.confirm(t("meeting.confirmCancelFollowing", { title: m.title })))
      void meetingsApi.cancelFollowing(m.id, m.occurrenceStart).then(refresh, () => setNotice(t("meeting.failed")));
  };
  const editFollowing = (m: Meeting) => void meetingsApi.following(m.id, m.occurrenceStart!).then((rest) => { setEditingFrom(m.occurrenceStart!); setEditing(rest); },
    () => setNotice(t("meeting.failed")));
  // Dropped on a new time (T-796): "You'll be notified of invitees' availability before you update the meeting time."
  const movable = (m: Meeting) => m.organizerId === me && m.type === 0 && !m.cancelled && !m.allDay && (m.recurrence === null || !!m.occurrenceStart);
  const dropped = (m: Meeting, minute: number, day: Date) => {
    const start = zonedInstant(day, minute, timeZone);
    if (start.getTime() === new Date(m.startAt).getTime()) return;
    const end = new Date(start.getTime() + new Date(m.endAt).getTime() - new Date(m.startAt).getTime());
    const people = m.invitees.filter((i) => i.userId && i.userId !== me);
    setDragged({ meeting: m, start, end, busy: people.length === 0 ? [] : null });
    if (people.length === 0) return;
    void meetingsApi.availability(people.map((p) => p.userId!), start.toISOString(), end.toISOString(), m.id)
      .then((all) => all.filter((a) => a.busy.some((b) => new Date(b.startAt) < end && new Date(b.endAt) > start))
        .map((a) => people.find((p) => p.userId === a.userId)?.displayName ?? ""))
      .catch(() => [] as string[])
      .then((busy) => setDragged((now) => (now && now.meeting === m && now.start === start ? { ...now, busy } : now)));
  };
  // A meeting chosen on the grid: its day's list goes to its row, where its buttons are (T-957).
  const [opened, setOpened] = useState<{ key: string } | null>(null);
  useEffect(() => {
    if (!opened) return;
    const row = [...document.querySelectorAll<HTMLElement>("[data-meeting]")].find((item) => item.dataset.meeting === opened.key);
    row?.scrollIntoView?.({ block: "center" });
    row?.focus({ preventScroll: true });
  }, [opened]);
  const openOnGrid = (m: Meeting, day: Date) => { setSelection(day); setOpened({ key: `${m.id}-${m.startAt}` }); };
  const sendMove = () => {
    if (!dragged) return;
    const { meeting: m, start, end } = dragged;
    const sent = m.occurrenceStart ? meetingsApi.moveOccurrence(m.id, m.occurrenceStart, start, end)
      : meetingsApi.update(m.id, {
        title: m.title, descriptionHtml: m.descriptionHtml, startAt: start.toISOString(), endAt: end.toISOString(), timeZone: m.timeZone,
        recurrence: m.recurrence,
        invitees: m.invitees.filter((i) => i.userId || i.email).map((i) => (i.userId ? { userId: i.userId, required: i.required } : { email: i.email!, required: i.required })),
      });
    void sent.then(() => { setDragged(null); refresh(); }).catch((failure) => setNotice(failure instanceof Error ? failure.message : t("meeting.failed")));
  };
  // "Search your calendar." Alt+Q (T-401; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14): the meetings
  // loaded for the days shown whose title holds the words typed, in time order, each with its day.
  const searching = query.trim().toLocaleLowerCase(i18n.language);
  const dayMeetings = searching
    ? listed.filter((m) => searching.split(/\s+/).every((word) => m.title.toLocaleLowerCase(i18n.language).includes(word)))
      .sort((a, b) => a.startAt.localeCompare(b.startAt))
    : onDay(selection);
  const dayOf = (m: Meeting) => format(daysOf(m, timeZone).first, { weekday: "short", day: "numeric", month: "short" });

  const dayHeads = shown.map((day) => {
      const count = onDay(day).filter((m) => !m.cancelled).length;
      return <button key={day.toISOString()} type="button" className={sameDay(day, selection) ? "is-selected" : ""} aria-label={[count > 0 ? t("calendar.dayWithMeetings", { day: fullDate(day), count }) : fullDate(day), ...dayNotes(day)].join(", ")} aria-pressed={sameDay(day, selection)} onClick={() => setSelection(day)}><span>{format(day, { weekday: "short" })}</span><strong>{format(day, { day: "numeric" })}</strong>{dayNotes(day).map((name) => <span key={name} className="bc-calendar-holiday">{name}</span>)}{sameDay(day, today) && <span className="bc-calendar-today">{t("calendar.today")}</span>}{count > 0 && <span className="bc-calendar-count" aria-hidden="true">{count}</span>}</button>;
    });
  // The grid of the days shown; searching and the month have their own lists.
  const onGrid = timeline && !searching && view !== "month";
  // "In split view, each calendar appears side-by-side", in the month too (T-1040).
  const besideNames = beside.split && beside.calendars.length > 0 ? [t("calendar.mine"), ...beside.calendars.map((c) => c.displayName)] : [];
  const month = { days: grid, month: selection, today, selection, timeZone, onPick: setSelection };

  return (
    <div className="bc-calendar">
      <header className="bc-calendar-header">
        <div><span className="bc-calendar-kicker">{t("calendar.workspace")}</span><h1>{t("nav.calendar")}</h1></div>
        <div className={`bc-calendar-controls${controlsMore ? " is-more" : ""}`}>
          {!isGuest && <>
            {(policy?.scheduleMeetings !== false || policy?.scheduleChannelMeetings !== false) &&
              <button type="button" className="bc-primary" title="Alt+N" onClick={() => setCreating(true)}><PlusOutlined aria-hidden="true" /> {t("meeting.new")}</button>}
            {policy?.scheduleMeetings !== false && policy?.privateMeetNow !== false &&
              <button type="button" onClick={() => setMeetingNow(true)}>{t("meeting.meetNow")}</button>}
            {policy?.webinars !== false && <button type="button" className="bc-narrow-extra" onClick={() => setCreatingWebinar(true)}>{t("webinar.new")}</button>}
            {policy?.townHalls !== false && <button type="button" className="bc-narrow-extra" onClick={() => setCreatingTownHall(true)}>{t("townHall.new")}</button>}
            {policy?.scheduleMeetings !== false && <button type="button" className="bc-narrow-extra" onClick={() => setManagingTemplates(true)}>{t("meetingTemplates.yours")}</button>}
            <button type="button" className="bc-narrow-extra" onClick={() => setReservingDesk(true)}>{t("desk.title")}</button>
          </>}
          <button type="button" className="bc-narrow-extra" onClick={() => setJoiningById(true)}>{t("meeting.joinById")}</button>
          <button type="button" className="bc-narrow-extra" onClick={() => setRecapsOpen(true)}>{t("recaps.title")}</button>
          <button type="button" className="bc-narrow-extra" title="Ctrl+P" onClick={() => setPrinting(true)}>{t("calendar.print")}</button>
          <span className={`bc-calendar-filter${hiddenKinds.length ? "" : " bc-narrow-extra"}`}>
            <button type="button" aria-expanded={filterOpen} onClick={() => setFilterOpen((o) => !o)}>
              {hiddenKinds.length ? t("calendar.filterCount", { count: hiddenKinds.length }) : t("calendar.filter")}</button>
            {filterOpen && <span role="group" aria-label={t("calendar.filter")} className="bc-calendar-filter-menu">
              {EVENT_KINDS.map((kind) => <label key={kind}><input type="checkbox" checked={!hiddenKinds.includes(kind)} onChange={() => toggleKind(kind)} />
                {t(`calendar.kind.${kind}`)}</label>)}
            </span>}
          </span>
          {!isGuest && <button type="button" className="bc-narrow-extra" onClick={() => setSharing(true)}>{t("calendar.share")}</button>}
          <span className="bc-calendar-saved-views bc-narrow-extra">
            <button type="button" aria-expanded={viewsOpen} onClick={() => setViewsOpen((o) => !o)}>{t("calendar.savedViews")}</button>
            {viewsOpen && <span role="group" aria-label={t("calendar.savedViews")} className="bc-calendar-filter-menu">
              {savedViews.map((v) => <span key={v.name} className="bc-calendar-saved-view">
                <button type="button" onClick={() => applyView(v)}>{v.name}</button>
                <button type="button" aria-label={t("calendar.deleteView", { name: v.name })} onClick={() => keepViews(savedViews.filter((o) => o.name !== v.name))}>×</button>
              </span>)}
              <input aria-label={t("calendar.viewName")} placeholder={t("calendar.viewName")} maxLength={40} value={viewName}
                onChange={(e) => setViewName(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") saveView(); }} />
              <button type="button" disabled={!viewName.trim()} onClick={saveView}>{t("calendar.saveView")}</button>
            </span>}
          </span>
          <label className="bc-calendar-declined bc-narrow-extra"><input type="checkbox" checked={showDeclined} onChange={(e) => setShowDeclined(e.target.checked)} />
            {t("calendar.showDeclined")}</label>
          {/* The calendar comes first: the rest of the controls are behind this, on a phone (T-922) and on a computer (T-948). */}
          <button type="button" className="bc-narrow-more" aria-label={t("calendar.moreControls")} aria-expanded={controlsMore} onClick={() => setControlsMore((open) => !open)}><MoreOutlined aria-hidden="true" /></button>
          <input ref={searchBox} type="search" className="bc-calendar-search bc-narrow-extra" aria-label={t("calendar.search")} placeholder={t("calendar.search")}
            title="Alt+Q" value={query} onChange={(e) => setQuery(e.target.value)} onKeyDown={(e) => { if (e.key === "Escape" && query) { e.stopPropagation(); setQuery(""); } }} />
          <span className="bc-calendar-nav">
          <button type="button" className="bc-narrow-extra" aria-pressed={navPane} onClick={() => setNavPane(!navPane)}>{t(navPane ? "calendar.hideNavigationPane" : "calendar.showNavigationPane")}</button>
          <button type="button" onClick={() => setSelection(today)}>{t("calendar.today")}</button>
          <button type="button" aria-label={view === "days" ? t("calendar.previousDays", { count: dayCount }) : t(view === "month" ? "calendar.previousMonth" : view === "day" ? "calendar.previousDay" : "calendar.previousWeek")}
            onClick={() => step(-1)}><LeftOutlined aria-hidden="true" /></button>
          <button type="button" aria-label={view === "days" ? t("calendar.nextDays", { count: dayCount }) : t(view === "month" ? "calendar.nextMonth" : view === "day" ? "calendar.nextDay" : "calendar.nextWeek")}
            onClick={() => step(1)}><RightOutlined aria-hidden="true" /></button>
          </span>
          <div role="group" aria-label={t("calendar.view")} className="bc-calendar-view">
            <button type="button" aria-pressed={view === "day"} onClick={() => setView("day")}>{t("calendar.day")}</button>
            <button type="button" aria-pressed={view === "workweek"} onClick={() => setView("workweek")}>{t("calendar.workWeek")}</button>
            <button type="button" aria-pressed={view === "week"} onClick={() => setView("week")}>{t("calendar.week")}</button>
            <button type="button" aria-pressed={view === "month"} onClick={() => setView("month")}>{t("calendar.month")}</button>
            <select aria-label={t("calendar.dayCount")} value={view === "days" ? dayCount : ""} onChange={(e) => showDays(Number(e.target.value))}>
              <option value="" disabled>{t("calendar.dayCount")}</option>
              {[2, 3, 4, 5, 6, 7].map((n) => <option key={n} value={n}>{t("calendar.daysCount", { count: n })}</option>)}
            </select>
          </div>
        </div>
      </header>
      <ExternalMeetingsSection timeZone={timeZone} />
      {sharing && <ShareCalendarDialog onClose={() => setSharing(false)} />}
      {printing && <PrintCalendarDialog from={range.from} to={range.to} timeZone={timeZone} onClose={() => setPrinting(false)} />}
      {!isGuest && <OtherCalendars from={range.from} to={range.to} timeZone={timeZone} day={selection} mine={onDay(selection)} onDay={(e) => covers(e, selection)}
        grid={onGrid} onShown={(calendars, split) => setBeside({ calendars, split })} chosen={otherOpen} onChosen={setOtherOpen} />}
      <div className={navPane ? "bc-calendar-body has-pane" : "bc-calendar-body"}>
        {navPane && <MiniMonth selection={selection} today={today} firstDay={firstDay} onPick={setSelection}>
          <fieldset className="bc-minimonth-calendars"><legend>{t("calendar.myCalendars")}</legend>
            <label><input type="checkbox" checked={showHolidays} onChange={(e) => setShowHolidays(e.target.checked)} />{t("calendar.holidays")}</label>
            {!isGuest && <label><input type="checkbox" checked={showDesks} onChange={(e) => setShowDesks(e.target.checked)} />{t("desk.calendar")}</label>}
          </fieldset>
        </MiniMonth>}
        <div className="bc-calendar-range"><div><h2>{view === "month" ? format(selection, { month: "long", year: "numeric" })
          : view === "day" ? <>{fullDate(selection)}{dayNotes(selection).map((name) => <span key={name} className="bc-calendar-holiday">{name}</span>)}</>
          : <>{format(shown[0]!, { day: "numeric", month: "long" })} – {format(shown[shown.length - 1]!, { day: "numeric", month: "long", year: "numeric" })}</>}</h2>
          <p>{t("calendar.timeZone", { zone: timeZone })}</p></div>
          {!searching && view !== "month" && <div className="bc-calendar-timeline-controls">
            <label><input type="checkbox" checked={timeline} onChange={(e) => setTimeline(e.target.checked)} />{t("calendar.showTimeline")}</label>
            {timeline && <label>{t("calendar.timeScale")}<select value={scale} onChange={(e) => setScale(Number(e.target.value) as TimeScale)}>
              {TIME_SCALES.map((s) => <option key={s} value={s}>{t("calendar.minutes", { count: s })}</option>)}
            </select></label>}
          </div>}
        </div>
        {view === "month" ? <SideBySide names={besideNames}>
          <MonthView {...month} holidaysOf={dayNotes} entriesOn={(day) => [...onDay(day).filter((m) => !m.cancelled).map((m) => (
            { key: `${m.id}-${m.startAt}`, startAt: m.startAt, allDay: m.allDay, title: m.title })), ...(beside.split ? [] : blocksOf(beside.calendars)(day))]} />
          {beside.split && beside.calendars.map((c) => <MonthView key={c.userId} {...month} name={c.displayName} holidaysOf={() => []} entriesOn={blocksOf([c])} />)}
        </SideBySide> : view === "day" || onGrid ? null : <div className="bc-calendar-days" role="group" aria-label={t("calendar.chooseDay")}>
          {dayHeads}
        </div>}
        {onGrid && dragged && <div className="bc-calendar-move" role="alertdialog" aria-label={t("meeting.sendUpdate")}>
          <p>{t("meeting.moveTo", { title: dragged.meeting.title, time: dateTimeFormat(i18n.language, { timeZone, hour: "2-digit", minute: "2-digit" }).format(dragged.start) })}
            {" "}{dragged.busy === null ? t("meeting.moveChecking") : dragged.busy.length > 0 ? t("meeting.moveBusy", { names: dragged.busy.join(", ") }) : t("meeting.moveFree")}</p>
          <button type="button" onClick={() => setDragged(null)}>{t("meeting.cancelEdit")}</button>
          <button type="button" className="bc-primary" disabled={dragged.busy === null} onClick={sendMove}>{t("meeting.sendUpdate")}</button>
        </div>}
        {onGrid && <SideBySide names={besideNames}>
          <DayTimeline meetingsOn={(day) => onDay(day).filter((m) => !m.cancelled)} days={view === "day" ? [selection] : shown} today={today} timeZone={timeZone} scale={scale}
            othersOn={beside.split ? undefined : blocksOf(beside.calendars)} onOther={(block) => setOtherOpen(block.key)}
            head={view === "day" ? undefined : dayHeads} canMove={movable} onMove={dropped} onOpen={openOnGrid}
            onNew={!isGuest && policy?.scheduleMeetings !== false ? (day, minute) => { setSelection(day); setNewAt(minute); setCreating(true); } : undefined} />
          {beside.split && beside.calendars.map((c) => <DayTimeline key={c.userId} name={c.displayName} meetingsOn={() => []} othersOn={blocksOf([c])}
            onOther={(block) => setOtherOpen(block.key)} days={view === "day" ? [selection] : shown} today={today} timeZone={timeZone} scale={scale}
            head={view === "day" ? undefined : shown.map((day) => <span key={day.toISOString()}><span>{format(day, { weekday: "short" })}</span><strong>{format(day, { day: "numeric" })}</strong></span>)} />)}
        </SideBySide>}
        <section className="bc-calendar-agenda" tabIndex={-1} aria-label={fullDate(selection)}>
          {/* The day view's heading already names the day. */}
          {searching ? <div className="bc-calendar-agenda-title"><div><span>{t("calendar.searchResults")}</span><h3>{t("calendar.searchFor", { query: query.trim() })}</h3></div></div>
            : view !== "day" && <div className="bc-calendar-agenda-title"><div><span>{t("calendar.selectedDay")}</span><h3>{fullDate(selection)}</h3>
              {dayNotes(selection).map((name) => <p key={name} className="bc-calendar-holiday">{name}</p>)}</div></div>}
          {notice && <p className="bc-calendar-unavailable" role="alert">{notice}
            {deniedRecap && <RequestRecapAccess meetingId={deniedRecap} />}
            <button type="button" onClick={() => { setNotice(null); setDeniedRecap(null); }}>{t("call.dismiss")}</button></p>}
          {meetings.isError && <div className="bc-calendar-unavailable" role="alert"><h4>{t("calendar.loadFailed")}</h4>
            <button type="button" onClick={() => void meetings.refetch()}>{t("calendar.retry")}</button></div>}
          {meetings.isSuccess && dayMeetings.length === 0 && (
            <div className="bc-calendar-unavailable"><span className="bc-calendar-icon"><CalendarOutlined aria-hidden="true" /></span><h4>{t(searching ? "calendar.noResults" : "calendar.noMeetings")}</h4><p>{t(searching ? "calendar.noResultsBody" : "calendar.noMeetingsBody")}</p></div>
          )}
          <ul className="bc-calendar-meetings">
            {dayMeetings.map((m) => (
              <li key={`${m.id}-${m.startAt}`} data-meeting={`${m.id}-${m.startAt}`} tabIndex={-1} className={[m.cancelled ? "is-cancelled" : "", m.myCategories?.length ? `bc-cat-${m.myCategories[0]}` : ""].join(" ").trim()}
                data-category={m.myCategories?.[0]} onKeyDown={(event) => {
                // On the meeting whose row has the focus (Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14):
                // "Join from meeting details." Alt+Shift+J (T-395) and "Join event" Ctrl+J; "Delete an event." Delete — the organiser
                // cancels it, after the usual question (T-399).
                if (event.key === "Delete" && !event.ctrlKey && !event.altKey && !event.shiftKey && !event.metaKey && removable(m)) {
                  event.preventDefault();
                  removeFromCalendar(m);
                  return;
                }
                // "Reply to meeting." Alt+R: a chat with the organiser; "Reply all to meeting." Ctrl+Alt+R: the meeting's chat (T-460).
                if (event.code === "KeyR" && event.altKey && !event.shiftKey && !event.metaKey
                  && !(event.target instanceof HTMLSelectElement || event.target instanceof HTMLInputElement)) {
                  if (event.ctrlKey) {
                    event.preventDefault();
                    navigate(`/chat?c=${m.conversationId}`);
                  } else if (m.organizerId !== me) {
                    event.preventDefault();
                    void searchApi.chatWith(m.organizerId).then((chat) => navigate(`/chat?c=${chat.id}`)).catch(() => undefined);
                  }
                  return;
                }
                if (m.cancelled || event.metaKey) return;
                const joinKey = event.code === "KeyJ" && ((event.altKey && event.shiftKey && !event.ctrlKey) || (event.ctrlKey && !event.altKey && !event.shiftKey));
                if (joinKey && calls.current !== m.conversationId) {
                  event.preventDefault();
                  calls.prepare(m.conversationId, m.title);
                } else if (event.code === "KeyF" && event.ctrlKey && event.altKey && !event.shiftKey && m.organizerId !== me && m.myResponse !== null) {
                  // "Forward an event." Ctrl+Alt+F (same page): an invitee forwards it (T-458).
                  event.preventDefault();
                  setForwarding(m);
                } else if (event.key === "Delete" && !event.ctrlKey && !event.altKey && !event.shiftKey && m.organizerId === me
                  && !(event.target instanceof HTMLSelectElement || event.target instanceof HTMLInputElement)) {
                  event.preventDefault();
                  cancel(m);
                }
              }}>
                <div className="bc-calendar-meeting-time">{searching && <>{dayOf(m)} · </>}{spanText(m, timeZone, i18n.language, t)}</div>
                <div className="bc-calendar-meeting-main">
                  <strong>{m.title}</strong>
                  {m.type === WEBINAR && <span className="bc-calendar-tag">{t("webinar.title")}</span>}
                  {m.type === TOWN_HALL && <span className="bc-calendar-tag">{t(m.eventStartedAt ? "townHall.live" : "townHall.title")}</span>}
                  {m.location && <span className="bc-calendar-tag">{t("meeting.atPlace", { name: m.location })}</span>}
                  {m.roomName && <span className="bc-calendar-tag">{t("meeting.inRoom", { name: m.roomName })}</span>}
                  <MeetingRoomCheckIn meeting={m} />
                  {m.recurrence && <span className="bc-calendar-tag bc-calendar-repeat">{repeatOf(m, m.recurrence)}</span>}
                  {m.cancelled && <span className="bc-calendar-tag">{t("meeting.cancelled")}</span>}
                  {!m.cancelled && m.organizerId !== me && m.myResponse !== null && <span className="bc-calendar-tag">{t(`meeting.response${m.myResponse}`)}</span>}
                </div>
                {(m.descriptionHtml || m.invitees.length > 0 || m.organizerId !== me) && <MeetingDetails meeting={m} />}
                {!m.cancelled && <ProposedTimes meeting={m} me={me} timeZone={timeZone} onDone={refresh} />}
                {removable(m) && <div className="bc-calendar-meeting-actions">
                  <button type="button" onClick={() => removeFromCalendar(m)}>{t("meeting.removeFromCalendar")}</button></div>}
                {!m.cancelled && <div className="bc-calendar-meeting-actions">
                  {m.organizerId !== me && m.myResponse !== null && (
                    <>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Accepted} onClick={() => answer(m, MeetingResponse.Accepted)}>{t("meeting.accept")}</button>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Tentative} onClick={() => answer(m, MeetingResponse.Tentative)}>{t("meeting.tentative")}</button>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Declined} onClick={() => answer(m, MeetingResponse.Declined)}>{t("meeting.decline")}</button>
                      {/* "Follow" (T-550): not attending, the meeting kept with its chat muted. */}
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Follow} onClick={() => answer(m, MeetingResponse.Follow)}>{t("meeting.follow")}</button>
                      <RsvpWithNote meeting={m} onDone={refresh} />
                      {m.timeProposals && !over(m) && <ProposeTime meeting={m} timeZone={timeZone} onDone={refresh} />}
                      {m.occurrenceStart && <label className="bc-calendar-occurrence-only"><input type="checkbox" checked={!!onlyOccurrence[rowKey(m)]}
                        onChange={(e) => setOnlyOccurrence((all) => ({ ...all, [rowKey(m)]: e.target.checked }))} />{t("meeting.onlyThisOccurrence")}</label>}
                    </>
                  )}
                  <button type="button" className="bc-primary" disabled={calls.current === m.conversationId} title="Alt+Shift+J" onClick={() => calls.prepare(m.conversationId, m.title)}>{t("meeting.join")}</button>
                  <button type="button" onClick={() => navigate(`/chat?c=${m.conversationId}`)}>{t("meeting.openChat")}</button>
                  {m.eventStaff && <button type="button" onClick={() => void townHallsApi.eventChat(m.id)
                    .then((chat) => navigate(`/chat?c=${chat.conversationId}`)).catch(() => setNotice(t("townHall.eventChatFailed")))}>{t("townHall.eventChat")}</button>}
                  <CopyMeetingLink meetingId={m.id} />
                  {m.organizerId === me && m.type === 0 && !m.cancelled && m.recurrence === null && <button type="button" onClick={() => setEditing(m)}>{t("meeting.edit")}</button>}
                  {/* Just this one of a series (T-960): its time, title and details. */}
                  {m.organizerId === me && m.type === 0 && !m.cancelled && m.recurrence !== null && m.occurrenceStart && <button type="button" onClick={() => setEditing(m)}>{t("meeting.editOne")}</button>}
                  {/* The series as a whole (T-946): the form needs the series itself, not this occurrence. */}
                  {m.organizerId === me && m.type === 0 && !m.cancelled && m.recurrence !== null && <button type="button"
                    onClick={() => void meetingsApi.get(m.id).then(setEditing, () => setNotice(t("meeting.failed")))}>{t("meeting.editSeries")}</button>}
                  {m.organizerId === me && m.type === TOWN_HALL && !m.eventStartedAt && <button type="button"
                    onClick={() => void townHallsApi.start(m.id).then(refresh).catch(() => undefined)}>{t("townHall.start")}</button>}
                  {m.type === TOWN_HALL && m.eventStartedAt && !m.cancelled && <button type="button"
                    onClick={() => void calls.previewAsAttendee(m.id)}>{t("townHall.preview")}</button>}
                  {m.organizerId === me && m.type === TOWN_HALL && !over(m) && <button type="button" onClick={() => setPresentersOf(m)}>{t("webinar.externalPresenters")}</button>}
                  {m.organizerId === me && m.type === WEBINAR && <button type="button" onClick={() => setRegistrationsOf(m)}>{t("webinar.registrations")}</button>}
                  {!m.cancelled && <button type="button" onClick={() => setNotesOf(m)}>{t("meetingNotes.open")}</button>}
                  {over(m) && <button type="button" onClick={() => setRecapOf(m)}>{t("recap.open")}</button>}
                  {/* The rest stands under "More" (T-947), so a meeting takes a line or two. */}
                  <button type="button" aria-expanded={moreOf === rowKey(m)} onClick={() => setMoreOf((now) => now === rowKey(m) ? null : rowKey(m))}>
                    {t("meeting.moreActions")} {moreOf === rowKey(m) ? <UpOutlined aria-hidden="true" /> : <DownOutlined aria-hidden="true" />}</button>
                  {moreOf === rowKey(m) && <div className="bc-calendar-meeting-more" role="group" aria-label={t("meeting.moreOf", { title: m.title })}>
                    {m.type !== WEBINAR && m.type !== TOWN_HALL && !m.cancelled && <MeetingJoinInfoButton meetingId={m.id} title={m.title} />}
                    {m.organizerId !== me && m.myResponse !== null && <button type="button" title="Ctrl+Alt+F" onClick={() => setForwarding(m)}>{t("meeting.forward")}</button>}
                    {m.organizerId === me && (m.type === 0 || m.type === TOWN_HALL) && <button type="button" onClick={() => setDuplicating(m)}>{t(m.type === TOWN_HALL ? "events.duplicate" : "meeting.duplicate")}</button>}
                    {/* How this meeting shows in my availability (T-349). */}
                    {!m.cancelled && <label className="bc-calendar-showas">{t("meeting.showAs")}
                      <select value={m.myShowAs ?? 0} onChange={(event) => void meetingsApi.setShowAs(m.id, Number(event.target.value)).then(refresh).catch(() => undefined)}>
                        {SHOW_AS.map((name, value) => <option key={name} value={value}>{t(`meeting.showAs_${name}`)}</option>)}
                      </select></label>}
                    {/* When I am reminded of it (T-1005): a series as a whole, whole days only when chosen. */}
                    {!m.cancelled && (m.organizerId === me || m.myResponse !== null) && <label className="bc-calendar-showas">{t("meeting.reminder")}
                      <select value={m.myReminder ?? ""} onChange={(event) => void meetingsApi.setReminder(m.id, event.target.value === "" ? null : Number(event.target.value))
                        .then(refresh).catch(() => undefined)}>
                        <option value="">{t("meeting.reminderUsual", { time: t(`meeting.reminder_${m.allDay ? -1 : usualReminder}`) })}</option>
                        {REMINDERS.map((minutes) => <option key={minutes} value={minutes}>{t(`meeting.reminder_${minutes}`)}</option>)}
                      </select></label>}
                    {/* "Category" (T-727): my own colour categories for this meeting, several at once. */}
                    {!m.cancelled && <span className="bc-calendar-categories" role="group" aria-label={t("meeting.category")}>
                      {MEETING_CATEGORIES.map((c) => {
                        const on = (m.myCategories ?? []).includes(c);
                        return <button key={c} type="button" className={`bc-calendar-category bc-cat-${c}`} aria-pressed={on}
                          aria-label={t(`meeting.category_${c}`)} title={t(`meeting.category_${c}`)}
                          onClick={() => void meetingsApi.setCategories(m.id, on ? (m.myCategories ?? []).filter((x) => x !== c) : [...(m.myCategories ?? []), c])
                            .then(refresh).catch(() => undefined)} />;
                      })}</span>}
                    <button type="button" onClick={() => setOptionsOf(m)}>{t("meetingOptions.title")}</button>
                    {m.organizerId === me && <MeetingRoomPicker meeting={m} onChanged={refresh} onError={setNotice} />}
                    {m.organizerId === me && !m.cancelled && m.type !== TOWN_HALL
                      && <button type="button" onClick={() => setBreakoutsOf(m)}>{t("breakout.title")}</button>}
                    {m.organizerId === me && m.recurrence && m.occurrenceStart && <>
                      {m.type === 0 && !m.cancelled && <button type="button" onClick={() => editFollowing(m)}>{t("meeting.editFollowing")}</button>}
                      <button type="button" onClick={() => cancelOne(m)}>{t("meeting.cancelOne")}</button>
                      {m.type === 0 && !m.cancelled && <button type="button" onClick={() => cancelFollowing(m)}>{t("meeting.cancelFollowing")}</button>}
                    </>}
                    {!over(m) && <button type="button" onClick={() => setRecapOf(m)}>{t("recap.open")}</button>}
                    {/* An event's Q&A leading up to it and after (T-872). */}
                    {!m.cancelled && (m.type === WEBINAR || m.type === TOWN_HALL) && <button type="button" onClick={() => setQaOf(m)}>{t("qa.title")}</button>}
                    {m.organizerId === me && (m.type === WEBINAR || m.type === TOWN_HALL) && <button type="button" onClick={() => setThemingOf(m)}>{t("eventTheming.title")}</button>}
                    {m.organizerId === me && <button type="button" onClick={() => setAttendanceOf(m)}>{t("attendance.open")}</button>}
                    {m.organizerId === me && <button type="button" onClick={() => cancel(m)}>{t("meeting.cancel")}</button>}
                  </div>}
                </div>}
              </li>
            ))}
          </ul>
        </section>
      </div>
      {recapsOpen && <RecapsDialog onClose={() => setRecapsOpen(false)} onOpen={(meeting) => { setRecapsOpen(false); setRecapOf(meeting); }} />}
      {qaOf && <EventQaSheet meetingId={qaOf.id} organizer={qaOf.organizerId === me} onClose={() => setQaOf(null)} />}
      {recapOf && <RecapDialog meeting={recapOf} onClose={closeRecap} onAttendance={() => { setAttendanceOf(recapOf); closeRecap(); }} />}
      {notesOf && <MeetingNotesDialog key={notesOf.id} meeting={notesOf} onClose={closeNotes} />}
      {attendanceOf && <AttendanceDialog meeting={attendanceOf} onClose={() => setAttendanceOf(null)} />}
      {optionsOf && <MeetingOptionsDialog meeting={optionsOf} me={me} onClose={() => setOptionsOf(null)} />}
      {breakoutsOf && <BreakoutPanel meetingId={breakoutsOf.id} onClose={() => setBreakoutsOf(null)} frame="bc-meeting-dialog"
        invitees={breakoutsOf.invitees.filter((i) => i.userId && i.userId !== breakoutsOf.organizerId)
          .map((i) => ({ userId: i.userId!, displayName: i.displayName ?? i.email ?? "" }))} />}
      {forwarding && <ForwardMeetingDialog meeting={forwarding} onClose={() => setForwarding(null)} onForwarded={refresh} />}
      {presentersOf && <TownHallPresentersDialog meeting={presentersOf} onClose={() => setPresentersOf(null)} />}
      {registrationsOf && <RegistrationsDialog meeting={registrationsOf} onClose={() => setRegistrationsOf(null)} />}
      {themingOf && <EventThemingDialog meeting={themingOf} onClose={() => setThemingOf(null)} />}
      {reservingDesk && <DeskDialog day={selection} timeZone={timeZone} onClose={() => setReservingDesk(false)} />}
      {creatingTownHall && <NewTownHallDialog day={selection} timeZone={timeZone} onClose={() => setCreatingTownHall(false)} onCreated={refresh} />}
      {creatingWebinar && <NewWebinarDialog day={selection} timeZone={timeZone} onClose={() => setCreatingWebinar(false)} onCreated={refresh} />}
      {meetingNow && <MeetNowDialog timeZone={timeZone} onClose={() => setMeetingNow(false)} onCreated={refresh}
        onOptions={(made) => setOptionsOf(made)}
        onStart={(made) => { setMeetingNow(false); calls.prepare(made.conversationId, made.title); }} />}
      {joiningById && <JoinByIdDialog onClose={() => setJoiningById(false)} />}
      {managingTemplates && <PersonalTemplatesDialog onClose={() => setManagingTemplates(false)} />}
      {creating && <NewMeetingDialog day={selection} startMinute={newAt} timeZone={timeZone} onClose={() => { setCreating(false); setNewAt(undefined); }} onCreated={refresh} />}
      {editing && <NewMeetingDialog day={selection} timeZone={editing.recurrence && !editing.occurrenceStart ? editing.timeZone : timeZone} edit={editing} following={editingFrom}
        onClose={() => { setEditing(null); setEditingFrom(undefined); }} onCreated={refresh} />}
      {duplicating?.type === TOWN_HALL && <NewTownHallDialog day={selection} timeZone={timeZone} from={duplicating} onClose={() => setDuplicating(null)} onCreated={refresh} />}
      {duplicating && duplicating.type !== TOWN_HALL && <NewMeetingDialog day={selection} timeZone={timeZone} from={duplicating} onClose={() => setDuplicating(null)} onCreated={refresh} />}
    </div>
  );
}

/** "RSVP with note" (T-549; Microsoft Support "Manage your calendar in Microsoft Teams", read 2026-12-14): an answer and a note the
 * organiser reads with it, then "Confirm". */
function RsvpWithNote({ meeting, onDone }: { meeting: Meeting; onDone: () => void }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [answer, setAnswer] = useState<number>(meeting.myResponse && meeting.myResponse !== MeetingResponse.None ? meeting.myResponse : MeetingResponse.Accepted);
  const [note, setNote] = useState("");
  const [failed, setFailed] = useState(false);
  if (!open) return <button type="button" onClick={() => setOpen(true)}>{t("meeting.rsvpWithNote")}</button>;
  return <form className="bc-calendar-rsvp" aria-label={t("meeting.rsvpWithNote")} onSubmit={(event) => {
    event.preventDefault();
    setFailed(false);
    void meetingsApi.respond(meeting.id, answer, note.trim() || undefined).then(() => { setOpen(false); setNote(""); onDone(); }, () => setFailed(true));
  }}>
    <label>{t("meeting.rsvpAnswer")}
      <select value={answer} onChange={(event) => setAnswer(Number(event.target.value))}>
        <option value={MeetingResponse.Accepted}>{t("meeting.accept")}</option>
        <option value={MeetingResponse.Tentative}>{t("meeting.tentative")}</option>
        <option value={MeetingResponse.Declined}>{t("meeting.decline")}</option>
        <option value={MeetingResponse.Follow}>{t("meeting.follow")}</option>
      </select></label>
    <label>{t("meeting.rsvpNote")}<textarea value={note} maxLength={500} rows={2} onChange={(event) => setNote(event.target.value)} /></label>
    <button type="submit">{t("meeting.rsvpConfirm")}</button>
    <button type="button" onClick={() => setOpen(false)}>{t("chat.cancel")}</button>
    {failed && <p role="alert">{t("meeting.rsvpFailed")}</p>}
  </form>;
}
