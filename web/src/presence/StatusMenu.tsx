import { Availability, presenceApi } from "../api/presence";
import { availabilityName } from "./PresenceDot";
import { rememberPresence } from "./presenceStore";

/** The statuses a person sets (Microsoft: Available, Busy, Do not disturb, Be right back, Appear away, Appear offline). */
export const SETTABLE = [Availability.Available, Availability.Busy, Availability.DoNotDisturb, Availability.BeRightBack, Availability.Away, Availability.Offline];

export async function chooseStatus(status: number | null) {
  rememberPresence((await presenceApi.setStatus(status)).presence);
}

export const statusLabelKey = (status: number) => status === Availability.Away ? "presence.appearAway"
  : status === Availability.Offline ? "presence.appearOffline" : `presence.${availabilityName(status)}`;
