import type { MyPresence } from "../api/presence";

/** Availability.DoNotDisturb; this module is loaded by api/presence, so it takes only types from it. */
const DO_NOT_DISTURB = 2;
let mine: MyPresence | null = null;

/** The newest answer about my own presence, from whatever asked or changed it. */
export function keepMyPresence(presence: MyPresence): MyPresence {
  mine = presence;
  return presence;
}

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
