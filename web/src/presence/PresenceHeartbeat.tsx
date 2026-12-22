import { useEffect } from "react";
import { presenceApi } from "../api/presence";
import { watchOutside } from "./outsideActivity";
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

/** The kind of client (device usage report, T-241): the Windows app (WebView2 host), a phone (Android, iOS/iPadOS) or a browser. */
export function clientPlatform(nav: Pick<Navigator, "userAgent" | "maxTouchPoints"> = navigator, host: unknown = (window as { chrome?: { webview?: unknown } }).chrome?.webview): string {
  if (host) return "windows";
  if (/Android/i.test(nav.userAgent)) return "android";
  // iPadOS asks for desktop sites and says "Macintosh"; a touch screen gives it away.
  if (/iPhone|iPad|iPod/.test(nav.userAgent) || (/Macintosh/.test(nav.userAgent) && nav.maxTouchPoints > 1)) return "ios";
  return "web";
}

/** Tells the server this window is open and whether someone is using it; a hidden tab or no input for five minutes is idle. */
export function PresenceHeartbeat() {
  useEffect(() => {
    const id = deviceId();
    let lastInput = Date.now();
    let active = true;
    // The computer is in use, also outside BlueChat (T-894); null when that is not watched.
    let outside: boolean | null = null;
    const platform = clientPlatform();
    const beat = () => { void presenceApi.heartbeat(id, active, platform).then(rememberPresence).catch(() => undefined); };
    const evaluate = () => {
      const now = active;
      active = outside ?? (document.visibilityState === "visible" && Date.now() - lastInput < IDLE_MS);
      if (active !== now) beat();
    };
    const onInput = () => { lastInput = Date.now(); if (!active) evaluate(); };
    const events = ["pointerdown", "keydown", "wheel", "touchstart"] as const;
    events.forEach((name) => window.addEventListener(name, onInput, { passive: true }));
    document.addEventListener("visibilitychange", evaluate);
    beat();
    const stopOutside = watchOutside(IDLE_MS, (inUse) => { outside = inUse; evaluate(); });
    const timer = window.setInterval(() => { evaluate(); beat(); }, BEAT_MS);
    return () => {
      window.clearInterval(timer);
      stopOutside();
      events.forEach((name) => window.removeEventListener(name, onInput));
      document.removeEventListener("visibilitychange", evaluate);
    };
  }, []);
  return null;
}
