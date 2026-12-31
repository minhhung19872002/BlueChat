import type { SystemEvent } from "../../api/types";

/** What a chat's line about a room says (T-1049): "meeting|start|release|room". */
export function roomEvent(title: string | null): { meetingId: string; startAt: string; releaseAt: string; room: string } | null {
  const [meetingId, startAt, releaseAt, ...room] = (title ?? "").split("|");
  return meetingId && startAt && releaseAt && room.length > 0 ? { meetingId, startAt, releaseAt, room: room.join("|") } : null;
}

/** The meetings' rooms somebody checked in to, or that were released, among a chat's messages: their questions are answered. */
export const answeredRooms = (events: readonly (SystemEvent | null)[]) => new Set(events.flatMap((event) => {
  const about = event?.type === "room.checkedIn" || event?.type === "room.released" ? roomEvent(event.title) : null;
  return about ? [`${about.meetingId}|${about.startAt}`] : [];
}));
