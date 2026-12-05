import { CalendarOutlined, LeftOutlined, PlusOutlined, RightOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { useCalls } from "../../media/CallProvider";
import { MeetingResponse, meetingsApi, type Meeting } from "../../api/meetings";
import { localeWeekStart } from "../../format";
import { useSession } from "../../store/session";
import { addDays, civilDayOf, civilToday, sameDay, startOfWeek, zonedInstant } from "./calendarDates";
import { MeetingOptionsDialog } from "./MeetingOptionsDialog";
import { AttendanceDialog } from "./AttendanceDialog";
import { NewMeetingDialog } from "./NewMeetingDialog";
import "./CalendarWorkspace.css";

/**
 * The Calendar screen (spec §9.2, T-145): a week in the person's time zone and first weekday, the meetings they organise
 * or are invited to on the chosen day — answer, cancel (organiser), open the meeting's chat — and a new meeting.
 */
export function CalendarWorkspace() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const calls = useCalls();
  const me = useSession((s) => s.me?.userId);
  const timeZone = useSession((s) => s.settings.timeZone) ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const configuredWeekStart = useSession((s) => s.settings.weekStart);
  const today = civilToday(new Date(), timeZone);
  const [selection, setSelection] = useState(() => civilToday(new Date(), timeZone));
  const [creating, setCreating] = useState(false);
  const [optionsOf, setOptionsOf] = useState<Meeting | null>(null);
  const [attendanceOf, setAttendanceOf] = useState<Meeting | null>(null);
  const firstDay = configuredWeekStart ?? localeWeekStart(i18n.language);
  const week = startOfWeek(selection, firstDay);
  const format = (date: Date, options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat(i18n.language, { ...options, timeZone: "UTC" }).format(date);
  const fullDate = (date: Date) => format(date, { dateStyle: "full" });
  const clock = new Intl.DateTimeFormat(i18n.language, { timeStyle: "short", timeZone });

  const range = { from: zonedInstant(week, 0, timeZone), to: zonedInstant(addDays(week, 7), 0, timeZone) };
  const key = ["meetings", range.from.toISOString()] as const;
  const meetings = useQuery({ queryKey: key, queryFn: () => meetingsApi.list(range.from, range.to) });
  const onDay = (day: Date) => (meetings.data ?? []).filter((m) => {
    const start = civilDayOf(new Date(m.startAt), timeZone);
    const end = civilDayOf(new Date(new Date(m.endAt).getTime() - 1), timeZone);
    return start.getTime() <= day.getTime() && day.getTime() <= end.getTime();
  });
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["meetings"] });
  const answer = (m: Meeting, response: number) => void meetingsApi.respond(m.id, response).then(refresh).catch(() => undefined);
  const cancel = (m: Meeting) => { if (window.confirm(t("meeting.confirmCancel", { title: m.title }))) void meetingsApi.cancel(m.id).then(refresh).catch(() => undefined); };
  const dayMeetings = onDay(selection);

  return (
    <div className="bc-calendar">
      <header className="bc-calendar-header">
        <div><span className="bc-calendar-kicker">{t("calendar.workspace")}</span><h1>{t("nav.calendar")}</h1></div>
        <div className="bc-calendar-controls">
          <button type="button" className="bc-primary" onClick={() => setCreating(true)}><PlusOutlined aria-hidden="true" /> {t("meeting.new")}</button>
          <button type="button" onClick={() => setSelection(today)}>{t("calendar.today")}</button>
          <button type="button" aria-label={t("calendar.previousWeek")} onClick={() => setSelection((day) => addDays(day, -7))}><LeftOutlined aria-hidden="true" /></button>
          <button type="button" aria-label={t("calendar.nextWeek")} onClick={() => setSelection((day) => addDays(day, 7))}><RightOutlined aria-hidden="true" /></button>
        </div>
      </header>
      <div className="bc-calendar-body">
        <div className="bc-calendar-range"><div><h2>{format(week, { day: "numeric", month: "long" })} – {format(addDays(week, 6), { day: "numeric", month: "long", year: "numeric" })}</h2><p>{t("calendar.timeZone", { zone: timeZone })}</p></div></div>
        <div className="bc-calendar-days" role="group" aria-label={t("calendar.chooseDay")}>
          {Array.from({ length: 7 }, (_, index) => {
            const day = addDays(week, index);
            const count = onDay(day).filter((m) => !m.cancelled).length;
            return <button key={day.toISOString()} type="button" className={sameDay(day, selection) ? "is-selected" : ""} aria-label={count > 0 ? t("calendar.dayWithMeetings", { day: fullDate(day), count }) : fullDate(day)} aria-pressed={sameDay(day, selection)} onClick={() => setSelection(day)}><span>{format(day, { weekday: "short" })}</span><strong>{format(day, { day: "numeric" })}</strong>{sameDay(day, today) && <span className="bc-calendar-today">{t("calendar.today")}</span>}{count > 0 && <span className="bc-calendar-count" aria-hidden="true">{count}</span>}</button>;
          })}
        </div>
        <section className="bc-calendar-agenda" aria-label={fullDate(selection)}>
          <div className="bc-calendar-agenda-title"><div><span>{t("calendar.selectedDay")}</span><h3>{fullDate(selection)}</h3></div></div>
          {meetings.isSuccess && dayMeetings.length === 0 && (
            <div className="bc-calendar-unavailable"><span className="bc-calendar-icon"><CalendarOutlined aria-hidden="true" /></span><h4>{t("calendar.noMeetings")}</h4><p>{t("calendar.noMeetingsBody")}</p></div>
          )}
          <ul className="bc-calendar-meetings">
            {dayMeetings.map((m) => (
              <li key={`${m.id}-${m.startAt}`} className={m.cancelled ? "is-cancelled" : ""}>
                <div className="bc-calendar-meeting-time">{clock.format(new Date(m.startAt))} – {clock.format(new Date(m.endAt))}</div>
                <div className="bc-calendar-meeting-main">
                  <strong>{m.title}</strong>
                  {m.recurrence && <span className="bc-calendar-tag">{t("meeting.repeats")}</span>}
                  {m.cancelled && <span className="bc-calendar-tag">{t("meeting.cancelled")}</span>}
                  {!m.cancelled && m.organizerId !== me && m.myResponse !== null && <span className="bc-calendar-tag">{t(`meeting.response${m.myResponse}`)}</span>}
                </div>
                {!m.cancelled && <div className="bc-calendar-meeting-actions">
                  {m.organizerId !== me && m.myResponse !== null && (
                    <>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Accepted} onClick={() => answer(m, MeetingResponse.Accepted)}>{t("meeting.accept")}</button>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Tentative} onClick={() => answer(m, MeetingResponse.Tentative)}>{t("meeting.tentative")}</button>
                      <button type="button" aria-pressed={m.myResponse === MeetingResponse.Declined} onClick={() => answer(m, MeetingResponse.Declined)}>{t("meeting.decline")}</button>
                    </>
                  )}
                  <button type="button" className="bc-primary" disabled={calls.inCall} onClick={() => calls.prepare(m.conversationId, m.title)}>{t("meeting.join")}</button>
                  <button type="button" onClick={() => navigate(`/chat?c=${m.conversationId}`)}>{t("meeting.openChat")}</button>
                  <button type="button" onClick={() => setOptionsOf(m)}>{t("meetingOptions.title")}</button>
                  {m.organizerId === me && <button type="button" onClick={() => setAttendanceOf(m)}>{t("attendance.open")}</button>}
                  {m.organizerId === me && <button type="button" onClick={() => cancel(m)}>{t("meeting.cancel")}</button>}
                </div>}
              </li>
            ))}
          </ul>
        </section>
      </div>
      {attendanceOf && <AttendanceDialog meeting={attendanceOf} onClose={() => setAttendanceOf(null)} />}
      {optionsOf && <MeetingOptionsDialog meeting={optionsOf} canEdit={optionsOf.organizerId === me} onClose={() => setOptionsOf(null)} />}
      {creating && <NewMeetingDialog day={selection} timeZone={timeZone} onClose={() => setCreating(false)} onCreated={refresh} />}
    </div>
  );
}
