import type { MyPresence } from "../api/presence";

/** Availability.DoNotDisturb; this module is loaded by api/presence, so it takes only types from it. */
const DO_NOT_DISTURB = 2;
let mine: MyPresence | null = null;
const watching = new Set<() => void>();

/** The newest answer about my own presence, from whatever asked or changed it. */
export function keepMyPresence(presence: MyPresence): MyPresence {
  mine = presence;
  watching.forEach((changed) => changed());
  return presence;
}

export function watchMyPresence(changed: () => void): () => void {
  watching.add(changed);
  return () => { watching.delete(changed); };
}

/** Monday to Friday, for whoever has set no work hours; days are bits, Sunday bit 0. */
export const USUAL_WORK_DAYS = 0b0111110;

/** The days I work (T-482), as last answered. */
export const myWorkDays = (): number => mine?.workDays || USUAL_WORK_DAYS;

/** When I start and stop work, in minutes after midnight, as last answered; 8:00 to 17:00 until I set them. */
export const myWorkHours = (): [start: number, end: number] => [mine?.workStartMinute ?? 8 * 60, mine?.workEndMinute ?? 17 * 60];

/**
 * Do not disturb (T-891): "they still receive chat messages, but banner notifications aren't displayed"; people on my priority access list
 * still come through (Microsoft Learn presence-admins, updated 2026-12-09, read 2026-12-22). Set by hand, or by sharing my screen (T-892).
 */
export function doNotDisturb(actorId?: string | null, now = Date.now()): boolean {
  if (!mine) return false;
  const chosen = mine.setStatus !== null && (!mine.setStatusUntil || Date.parse(mine.setStatusUntil) > now) ? mine.setStatus : null;
  const on = chosen === null ? mine.presence.activity === "Presenting" : chosen === DO_NOT_DISTURB;
  return on && !(actorId && mine.priorityAccess.includes(actorId));
}
