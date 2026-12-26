import { readerTime } from "../format";
import { Availability, WorkLocation, presenceApi } from "../api/presence";
import { availabilityName } from "./PresenceDot";
import { rememberPresence } from "./presenceStore";

/** The statuses a person sets (Microsoft: Available, Busy, Do not disturb, Be right back, Appear away, Appear offline). */
export const SETTABLE = [Availability.Available, Availability.Busy, Availability.DoNotDisturb, Availability.BeRightBack, Availability.Away, Availability.Offline];

export async function chooseStatus(status: number | null) {
  rememberPresence((await presenceApi.setStatus(status)).presence);
}

export const statusLabelKey = (status: number) => status === Availability.Away ? "presence.appearAway"
  : status === Availability.Offline ? "presence.appearOffline" : `presence.${availabilityName(status)}`;

/** The work locations a person picks for the day (T-476). */
export const WORK_LOCATIONS = [WorkLocation.Office, WorkLocation.Remote];

export const workLocationLabelKey = (location: number) => location === WorkLocation.Office ? "presence.workOffice" : "presence.workRemote";

/** Sets (or with null clears) where I work today; it lasts until the end of my day here (T-476). */
export async function chooseWorkLocation(location: number | null, now = new Date()) {
  const endOfDay = new Date(readerTime(now, 1, 0).getTime() - 1);
  rememberPresence((await presenceApi.setWorkLocation(location, location === null ? null : endOfDay.toISOString())).presence);
}
