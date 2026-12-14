import { useSyncExternalStore } from "react";
import { askKeptOnTopHost, inDesktopApp, onHost } from "./bridge";

/**
 * Whether the desktop app's window is pinned on top (T-469), as the host last said. Teams' "Settings and more" reads "Pin window on
 * top" or "Unpin window" by the same state (Teams desktop, compared by hand 2026-12-14). Outside the desktop app it is always false.
 */
let kept = false;
let started = false;
const listeners = new Set<() => void>();

function start() {
  if (started || !inDesktopApp()) return;
  started = true;
  onHost((message) => {
    if (message.type !== "keptOnTop" || message.on === kept) return;
    kept = message.on;
    listeners.forEach((listener) => listener());
  });
  askKeptOnTopHost();
}

function subscribe(listener: () => void) {
  start();
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function useKeptOnTop(): boolean {
  return useSyncExternalStore(subscribe, () => kept, () => false);
}
