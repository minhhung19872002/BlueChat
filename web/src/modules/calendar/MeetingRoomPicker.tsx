import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi, type Meeting } from "../../api/meetings";

/**
 * Changing or freeing a meeting's room after it was scheduled (T-512): its organiser opens the rooms, each shown as free or busy at the
 * meeting's time (the meeting's own booking aside); the server checks every occurrence of a series and refuses a clash.
 */
export function MeetingRoomPicker({ meeting, onChanged, onError }: {
  meeting: Meeting; onChanged: (meeting: Meeting) => void; onError: (message: string) => void;
}) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const rooms = useQuery({
    queryKey: ["meeting-rooms", meeting.startAt, meeting.endAt, meeting.id],
    queryFn: () => meetingsApi.bookableRooms(meeting.startAt, meeting.endAt, meeting.id), enabled: open,
  });
  if (!open) {
    return <button type="button" onClick={() => setOpen(true)}>{t(meeting.roomName ? "meeting.changeRoom" : "meeting.addRoom")}</button>;
  }
  return <label className="bc-calendar-showas">{t("meeting.room")}
    <select value={meeting.roomId ?? ""} disabled={!rooms.data} onChange={(event) => void meetingsApi.setRoom(meeting.id, event.target.value || null)
      .then((changed) => { setOpen(false); onChanged(changed); })
      .catch((failure: unknown) => onError(failure instanceof Error ? failure.message : t("meeting.failed")))}>
      <option value="">{t("meeting.noRoom")}</option>
      {(rooms.data ?? []).map((r) => <option key={r.id} value={r.id} disabled={r.available === false}>
        {[r.name, r.building, r.capacity ? t("meeting.roomCapacity", { count: r.capacity }) : null].filter(Boolean).join(" · ")}
        {" — "}{t(r.available === false ? "meeting.roomBusy" : "meeting.roomFree")}</option>)}
    </select>
  </label>;
}
