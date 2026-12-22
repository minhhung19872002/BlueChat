import { notification } from "antd";
import { useEffect, useMemo, useRef, useSyncExternalStore } from "react";
import { useTranslation } from "react-i18next";
import { Availability } from "../api/presence";
import { inDesktopApp, notifyHost } from "../desktop/bridge";
import { knownPresence, onPresence, watchPresence } from "../presence/presenceStore";
import { useSession } from "../store/session";
import { notifySound } from "./notifySound";
import { mutedAll, quietInCall } from "./quietInCall";
import { doNotDisturb } from "../presence/myPresence";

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
  const next = on ? [...others, person].slice(-MAX_PEOPLE) : others;
  localStorage.setItem(KEY, JSON.stringify(next));
  changed.forEach((listener) => listener());
  saveAlerts(next);
}

/** Kept with my settings too, so every device has the same people (T-578). */
function saveAlerts(people: AlertPerson[]) {
  const session = useSession.getState();
  if (!session.me || !session.settings) return;
  // Loaded when needed: the client brings the whole i18n set-up with it.
  void import("../api/client").then(({ api }) => api.saveSettings({ ...session.settings, availabilityAlerts: people }))
    .then((saved) => useSession.getState().setSettings(saved)).catch(() => undefined);
}

/** Takes the list my settings hold; a list only on this device (from before T-578) goes up to them once. */
export function syncAvailabilityAlerts(fromSettings: AlertPerson[] | undefined) {
  const here = alertPeople();
  if (fromSettings === undefined || (fromSettings.length === 0 && here.length > 0)) {
    if (here.length > 0) saveAlerts(here);
    return;
  }
  if (JSON.stringify(fromSettings) === JSON.stringify(here)) return;
  localStorage.setItem(KEY, JSON.stringify(fromSettings.slice(-MAX_PEOPLE)));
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
  const synced = useSession((state) => state.settings?.availabilityAlerts);
  useEffect(() => syncAvailabilityAlerts(synced), [synced]);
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
        if (quietInCall() || mutedAll() || doNotDisturb(person.userId)) continue;
        const message = t("notify.nowAvailable", { name: person.name });
        notifyHost(message, "", `/chat`);
        if (inDesktopApp()) continue;
        if (sound) notifySound();
        notification.open({ key: `available:${person.userId}`, message });
      }
    };
    check();
    const stopListening = onPresence(check);
    return () => { stopListening(); stopWatching(); };
  }, [people, sound, t]);
  return null;
}
