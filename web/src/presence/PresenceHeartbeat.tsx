import { useEffect } from "react";
import { presenceApi } from "../api/presence";
import { rememberPresence } from "./presenceStore";

/** Beats every 30 seconds (the server forgets a device after 90). */
const BEAT_MS = 30_000;
/** BlueChat's own idle time: Microsoft says "inactive for a few minutes" (docs/00 D25). */
export const IDLE_MS = 5 * 60_000;

/** One id per tab (sessionStorage): tabs of one browser are separate devices, or an idle hidden tab would keep
 * overwriting the active one's state (review 2026-11-30). */
function deviceId(): string {
  const key = "bc.presence.device";
  let id = sessionStorage.getItem(key);
  if (!id) {
    id = crypto.randomUUID().replace(/-/g, "");
    sessionStorage.setItem(key, id);
  }
  return id;
}

/** Tells the server this window is open and whether someone is using it; a hidden tab or no input for five minutes is idle. */
export function PresenceHeartbeat() {
  useEffect(() => {
    const id = deviceId();
    let lastInput = Date.now();
    let active = true;
    const beat = () => { void presenceApi.heartbeat(id, active).then(rememberPresence).catch(() => undefined); };
    const evaluate = () => {
      const now = active;
      active = document.visibilityState === "visible" && Date.now() - lastInput < IDLE_MS;
      if (active !== now) beat();
    };
    const onInput = () => { lastInput = Date.now(); if (!active) evaluate(); };
    const events = ["pointerdown", "keydown", "wheel", "touchstart"] as const;
    events.forEach((name) => window.addEventListener(name, onInput, { passive: true }));
    document.addEventListener("visibilitychange", evaluate);
    beat();
    const timer = window.setInterval(() => { evaluate(); beat(); }, BEAT_MS);
    return () => {
      window.clearInterval(timer);
      events.forEach((name) => window.removeEventListener(name, onInput));
      document.removeEventListener("visibilitychange", evaluate);
    };
  }, []);
  return null;
}
