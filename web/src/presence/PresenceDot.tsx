import { useTranslation } from "react-i18next";
import { Availability } from "../api/presence";
import { usePresence } from "./presenceStore";
import "./presence.css";

const NAMES: Record<number, string> = {
  [Availability.Available]: "available", [Availability.Busy]: "busy", [Availability.DoNotDisturb]: "dnd",
  [Availability.BeRightBack]: "brb", [Availability.Away]: "away", [Availability.Offline]: "offline",
};

export const availabilityName = (availability: number) => NAMES[availability] ?? "offline";

/** A person's availability as a small dot with its name for screen readers; out of office adds a ring. */
export function PresenceDot({ userId }: { userId: string | null | undefined }) {
  const { t } = useTranslation();
  const presence = usePresence(userId);
  if (!presence) return null;
  const name = availabilityName(presence.availability);
  const activity = presence.activity === "InAMeeting" ? "inAMeeting" : presence.activity === "InACall" ? "inACall" : null;
  const label = t(activity ? `presence.${activity}` : `presence.${name}`) + (presence.outOfOffice ? ` · ${t("presence.outOfOffice")}` : "");
  return <span className={`bc-presence bc-presence-${name}${presence.outOfOffice ? " bc-presence-oof" : ""}`} role="img" aria-label={label} title={label} />;
}
