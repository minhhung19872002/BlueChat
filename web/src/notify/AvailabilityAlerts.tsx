import { notification } from "antd";
import { useEffect, useMemo, useRef, useSyncExternalStore } from "react";
import { useTranslation } from "react-i18next";
import { Availability } from "../api/presence";
import { inDesktopApp, notifyHost } from "../desktop/bridge";
import { knownPresence, onPresence, watchPresence } from "../presence/presenceStore";
import { useSession } from "../store/session";
import { playChime } from "./chime";
import { quietInCall } from "./quietInCall";

const KEY = "bc.presence.alerts";
const MAX_PEOPLE = 50;
const changed = new Set<() => void>();

export interface AlertPerson { userId: string; name: string }

/** The people whose becoming available I am told of (T-360), on this device. */
export function alertPeople(): AlertPerson[] {
  try {
    const value = JSON.parse(localStorage.getItem(KEY) ?? "[]") as AlertPerson[];
    return Array.isArray(value) ? value.filter((item) => typeof item?.userId === "string") : [];
  } catch {
    return [];
  }
}

export function setAvailabilityAlert(person: AlertPerson, on: boolean) {
  const others = alertPeople().filter((item) => item.userId !== person.userId);
  localStorage.setItem(KEY, JSON.stringify(on ? [...others, person].slice(-MAX_PEOPLE) : others));
  changed.forEach((listener) => listener());
}

function subscribe(listener: () => void) { changed.add(listener); return () => { changed.delete(listener); }; }

/** Everyone I am told of, for Settings (T-360). */
export function useAlertPeople(): AlertPerson[] {
  const raw = useSyncExternalStore(subscribe, () => localStorage.getItem(KEY) ?? "[]");
  // eslint-disable-next-line react-hooks/exhaustive-deps
  return useMemo(() => alertPeople(), [raw]);
}

/** Whether I am told when this person becomes available. */
export function useAvailabilityAlert(userId: string): boolean {
  return useSyncExternalStore(subscribe, () => alertPeople().some((item) => item.userId === userId));
}

/**
 * Tells me when someone I chose becomes available (T-360): Teams' "Notify when available" from a person's card (used as a user, not
 * compared again). Watches them while BlueChat is open; a change from any other status to Available gives one notification.
 */
export function AvailabilityAlerts() {
  const { t } = useTranslation();
  const sound = useSession((state) => state.settings.notificationSound ?? true);
  const people = useSyncExternalStore(subscribe, () => localStorage.getItem(KEY) ?? "[]");
  const last = useRef(new Map<string, number>());
  useEffect(() => {
    const chosen = alertPeople();
    if (chosen.length === 0) return;
    const stopWatching = watchPresence(chosen.map((person) => person.userId));
    const check = () => {
      for (const person of chosen) {
        const presence = knownPresence(person.userId);
        if (!presence) continue;
        const before = last.current.get(person.userId);
        last.current.set(person.userId, presence.availability);
        // Only a change seen here counts: not the first answer after opening BlueChat.
        if (before === undefined || before === presence.availability || presence.availability !== Availability.Available) continue;
        if (quietInCall()) continue;
        const message = t("notify.nowAvailable", { name: person.name });
        notifyHost(message, "", `/chat`);
        if (inDesktopApp()) continue;
        if (sound) playChime();
        notification.open({ key: `available:${person.userId}`, message, placement: "bottomRight" });
      }
    };
    check();
    const stopListening = onPresence(check);
    return () => { stopListening(); stopWatching(); };
  }, [people, sound, t]);
  return null;
}
