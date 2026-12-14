import { useQuery } from "@tanstack/react-query";
import { useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { meetingsApi } from "../../api/meetings";
import { zonedInstant } from "./calendarDates";

/** The start and end, as ISO instants, of a form's date ("yyyy-mm-dd"), time ("hh:mm") and length in the organiser's time zone. */
export function formSpan(date: string, time: string, minutes: number, timeZone: string): { from: string; to: string } {
  const [hours, mins] = time.split(":").map(Number);
  const start = date && time ? zonedInstant(new Date(`${date}T00:00:00Z`), (hours ?? 0) * 60 + (mins ?? 0), timeZone) : null;
  const from = start && !Number.isNaN(start.getTime()) ? start.toISOString() : "";
  return { from, to: from ? new Date(new Date(from).getTime() + minutes * 60_000).toISOString() : "" };
}

/**
 * Choosing one of the organisation's rooms in a scheduling form: meetings (T-511, narrowed by building and seats T-513) and events
 * (T-523; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-14: "Room availability indicators" show whether
 * a room is free before it is confirmed for a Teams event). Each room says whether it is free at the form's time; a busy one cannot
 * be picked. Nothing shows when the organisation has no rooms.
 */
export function useRoomChoice(from: string, to: string, seatsHint: number): { room: string; busy: boolean; view: ReactNode } {
  const { t } = useTranslation();
  const [room, setRoom] = useState("");
  const [building, setBuilding] = useState("");
  const [seats, setSeats] = useState("");
  const rooms = useQuery({ queryKey: ["meeting-rooms", from, to], queryFn: () => meetingsApi.bookableRooms(from, to), enabled: from !== "" });
  const all = rooms.data ?? [];
  const chosen = all.find((r) => r.id === room);
  const buildings = [...new Set(all.map((r) => r.building).filter((b): b is string => !!b))].sort();
  const needed = Number(seats) || 0;
  const shown = all.filter((r) => r.id === room || ((!building || r.building === building) && (needed === 0 || (r.capacity ?? 0) >= needed)));
  const view = all.length === 0 ? null : <>
    <div className="bc-meeting-when">
      {buildings.length > 1 && <label>{t("meeting.roomBuilding")}
        <select value={building} onChange={(e) => setBuilding(e.target.value)}>
          <option value="">{t("meeting.anyBuilding")}</option>
          {buildings.map((b) => <option key={b} value={b}>{b}</option>)}
        </select></label>}
      <label>{t("meeting.roomSeats")}
        <input type="number" min={1} max={10000} value={seats} placeholder={String(seatsHint)} onChange={(e) => setSeats(e.target.value)} /></label>
    </div>
    <label>{t("meeting.room")}
      <select value={room} onChange={(e) => setRoom(e.target.value)}>
        <option value="">{t(shown.length === 0 ? "meeting.noRoomFits" : "meeting.noRoom")}</option>
        {shown.map((r) => <option key={r.id} value={r.id} disabled={r.available === false && r.id !== room}>
          {[r.name, r.building, r.capacity ? t("meeting.roomCapacity", { count: r.capacity }) : null].filter(Boolean).join(" · ")}
          {" — "}{t(r.available === false ? "meeting.roomBusy" : "meeting.roomFree")}</option>)}
      </select>
    </label>
    {chosen?.available === false && <p role="alert">{t("meeting.roomTaken", { name: chosen.name })}</p>}
  </>;
  return { room, busy: chosen?.available === false, view };
}

/** Books the chosen room once the meeting or event exists; someone taking it meanwhile leaves it without one, and says so. */
export async function bookChosenRoom<M extends { id: string }>(meeting: M, room: string, onError: (message: string) => void, failed: string): Promise<M> {
  if (!room) return meeting;
  try {
    return (await meetingsApi.setRoom(meeting.id, room)) as unknown as M;
  } catch (failure) {
    onError(failure instanceof Error ? failure.message : failed);
    return meeting;
  }
}
