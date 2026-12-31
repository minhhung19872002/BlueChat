import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingsApi, type Meeting } from "../../api/meetings";

/** People can check in from this long before the start (T-1049), as the server decides. */
const OPENS_MS = 20 * 60_000;
export const RoomCheckInState = { Asked: 0, CheckedIn: 1, Released: 2 } as const;

/** "Check in" to a meeting's room (T-1049): the room is kept, and the chat says so. */
export function RoomCheckInButton({ meetingId, startAt }: { meetingId: string; startAt: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [state, setState] = useState<"idle" | "busy" | "done">("idle");
  const [error, setError] = useState<string | null>(null);
  if (state === "done") return null;
  return <>
    <button type="button" className="bc-room-check-in" disabled={state === "busy"} onClick={() => {
      setState("busy");
      setError(null);
      meetingsApi.checkInToRoom(meetingId, startAt).then(() => setState("done"), (failure: unknown) => {
        setState("idle");
        setError(failure instanceof ApiError && failure.title ? failure.title : t("meeting.failed"));
      }).finally(() => void queryClient.invalidateQueries({ queryKey: ["meetings"] }));
    }}>{t("meeting.checkIn")}</button>
    {error && <span role="alert"> {error}</span>}
  </>;
}

/** A meeting's room in the calendar: whether someone checked in, or the button to do so while there is time. */
export function MeetingRoomCheckIn({ meeting }: { meeting: Meeting }) {
  const { t } = useTranslation();
  const [now, setNow] = useState(() => Date.now());
  const waits = Boolean(meeting.roomId && meeting.roomReleaseMinutes) && meeting.roomCheckIn !== RoomCheckInState.CheckedIn && !meeting.cancelled;
  const [opens, ends] = [new Date(meeting.startAt).getTime() - OPENS_MS, new Date(meeting.endAt).getTime()];
  const soon = waits && now < ends && opens - now < 24 * 3_600_000;
  useEffect(() => {
    if (!soon) return;
    const timer = window.setInterval(() => setNow(Date.now()), 30_000);
    return () => window.clearInterval(timer);
  }, [soon]);
  if (meeting.roomCheckIn === RoomCheckInState.Released) return <span className="bc-calendar-tag">{t("meeting.roomReleased")}</span>;
  if (meeting.roomId && meeting.roomReleaseMinutes && meeting.roomCheckIn === RoomCheckInState.CheckedIn) return <span className="bc-calendar-tag">{t("meeting.checkedIn")}</span>;
  return waits && now >= opens && now < ends ? <RoomCheckInButton meetingId={meeting.id} startAt={meeting.startAt} /> : null;
}
