import { useSyncExternalStore } from "react";
import { askWindowsQuietHost, inDesktopApp, onHost } from "./bridge";

/**
 * Windows' own "Do not disturb", as the desktop app last said (T-909; Microsoft Support "What's new in Microsoft Teams", May 2026, read
 * 2026-12-22: Teams notifications are silenced while it is on). In a browser it is always false: the browser asks Windows itself.
 */
let quiet = false;
let started = false;
const listeners = new Set<() => void>();

function start() {
  if (started || !inDesktopApp()) return;
  started = true;
  onHost((message) => {
    if (message.type !== "windowsQuiet" || message.on === quiet) return;
    quiet = message.on;
    listeners.forEach((listener) => listener());
  });
  askWindowsQuietHost();
}

export function windowsQuiet(): boolean {
  start();
  return quiet;
}

export function useWindowsQuiet(): boolean {
  return useSyncExternalStore((listener) => {
    start();
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  }, () => quiet, () => false);
}
