import { daysOf, spanText } from "../calendar/wholeDays";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { civilDayOf, zonedInstant } from "../calendar/calendarDates";
import { meetingsApi } from "../../api/meetings";
import { NewMeetingDialog } from "../calendar/NewMeetingDialog";
import { useSession } from "../../store/session";

const DAY_MS = 86_400_000;

/**
 * A channel's calendar (T-547). Microsoft Support "See all your meetings in Microsoft Teams" (read 2026-12-14): "you and other channel
 * members will be able to view and join channel meetings"; it "only shows the events for a specific channel"; "Channel calendars aren't
 * currently available in private channels". Here: a week of the channel's meetings, a week back or on, join, and a new event in it.
 */
export function ChannelCalendar({ teamId, channelId, timeZone, onJoin, canSchedule = true }: {
  teamId: string; channelId: string; timeZone: string;
  /** Joins a meeting from its post (its chat). */
  onJoin?: (postId: string) => void;
  canSchedule?: boolean;
}) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const [start, setStart] = useState(() => zonedInstant(civilDayOf(new Date(), timeZone), 0, timeZone));
  const [adding, setAdding] = useState(false);
  const [added, setAdded] = useState<string[]>([]);
  const [addFailed, setAddFailed] = useState(false);
  const me = useSession((s) => s.me?.userId);
  const end = new Date(start.getTime() + 7 * DAY_MS);
  const key = ["channel-meetings", teamId, channelId, start.toISOString()];
  const meetings = useQuery({ queryKey: key, queryFn: () => meetingsApi.channel(teamId, channelId, start, end) });
  const dayFormat = dateFormat(i18n.language, { weekday: "long", day: "numeric", month: "long" });
  const time = dateFormat(i18n.language, { hour: "2-digit", minute: "2-digit" });
  const days = Array.from({ length: 7 }, (_, index) => new Date(start.getTime() + index * DAY_MS));
  const now = Date.now();
  return (
    <section className="bc-channel-calendar" aria-label={t("posts.calendar")}>
      <div className="bc-channel-calendar-bar">
        <button type="button" onClick={() => setStart(new Date(start.getTime() - 7 * DAY_MS))}>{t("posts.calendarPrevious")}</button>
        <button type="button" onClick={() => setStart(new Date(start.getTime() + 7 * DAY_MS))}>{t("posts.calendarNext")}</button>
        {canSchedule && <button type="button" className="bc-people-primary" onClick={() => setAdding(true)}>{t("posts.calendarAdd")}</button>}
      </div>
      {meetings.isError && <p role="alert">{t("posts.calendarFailed")}</p>}
      {addFailed && <p role="alert">{t("posts.calendarAddFailed")}</p>}
      {meetings.isSuccess && meetings.data.length === 0 && <p>{t("posts.calendarEmpty")}</p>}
      {days.map((day) => {
        const items = (meetings.data ?? []).filter((m) => { if (m.allDay) { const { first, last } = daysOf(m, timeZone); const shown = civilDayOf(day, timeZone); return first <= shown && shown <= last; } const at = new Date(m.startAt); return at >= day && at.getTime() < day.getTime() + DAY_MS; });
        if (items.length === 0) return null;
        return <div key={day.toISOString()}>
          <h3>{dayFormat.format(day)}</h3>
          <ul>{items.map((m) => <li key={`${m.id}-${m.startAt}`} className={m.cancelled ? "is-cancelled" : undefined}>
            <time dateTime={m.startAt}>{m.allDay ? spanText(m, timeZone, i18n.language, t) : `${time.format(new Date(m.startAt))}–${time.format(new Date(m.endAt))}`}</time>
            <span>{m.title}</span>
            {m.cancelled ? <span>{t("posts.calendarCancelled")}</span>
              : onJoin && new Date(m.endAt).getTime() > now && <button type="button" aria-label={t("posts.calendarJoin", { title: m.title })}
                onClick={() => onJoin(m.conversationId)}>{t("meeting.join")}</button>}
            {/* "To add a channel event to your personal calendar … select Add to calendar" (T-548). */}
            {!m.cancelled && m.organizerId !== me && (m.myResponse === null || m.myResponse === undefined) && (added.includes(m.id)
              ? <span role="status">{t("posts.calendarAdded")}</span>
              : <button type="button" aria-label={t("posts.calendarAddMine", { title: m.title })}
                onClick={() => { setAddFailed(false); void meetingsApi.addToCalendar(m.id).then(() => setAdded((list) => [...list, m.id]), () => setAddFailed(true)); }}>
                {t("posts.calendarAddMineShort")}</button>)}
          </li>)}</ul>
        </div>;
      })}
      {adding && <NewMeetingDialog day={civilDayOf(start, timeZone)} timeZone={timeZone} initialChannel={`${teamId}/${channelId}`} onClose={() => setAdding(false)}
        onCreated={() => { setAdding(false); void queryClient.invalidateQueries({ queryKey: ["channel-meetings", teamId, channelId] }); }} />}
    </section>
  );
}
