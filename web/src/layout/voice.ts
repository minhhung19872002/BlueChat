import { useSyncExternalStore } from "react";
import { inDesktopApp } from "../desktop/bridge";
import { isPopOutWindow } from "./popOut";

/**
 * Several windows of BlueChat are open, one of them speaks (BUG-236): the ringtone, notification sounds and, for popped-out windows,
 * the notices themselves come from one window only. It is the main window used last; when it closes, the next one takes over (a Web Lock,
 * which the browser gives up with the window). A pop-out speaks only while no main window is open, and in the desktop app never: the
 * main window is always there, in the tray at least, and only it hears of Windows' "Do not disturb".
 */
const LOCK = "bc-voice";

let speaking = true;
const listeners = new Set<() => void>();
function set(value: boolean) {
  if (speaking === value) return;
  speaking = value;
  listeners.forEach((listener) => listener());
}

export const speaks = () => speaking;

export function useSpeaks(): boolean {
  return useSyncExternalStore((listener) => { listeners.add(listener); return () => { listeners.delete(listener); }; }, speaks);
}

/** Takes part in choosing the window that speaks, until the returned function is called. */
export function shareVoice(popOut = isPopOutWindow()): () => void {
  if (popOut && inDesktopApp()) {
    set(false);
    return () => set(true);
  }

  const locks = navigator.locks as LockManager | undefined;
  if (!locks) return () => undefined; // an old browser: every window speaks, as before
  let over = false;
  let release: (() => void) | undefined;
  let waiting: AbortController | undefined;
  const hold = () => {
    if (over) return undefined;
    waiting = undefined;
    set(true);
    return new Promise<void>((resolve) => { release = resolve; });
  };
  // Taken by another window: this one waits its turn again.
  const lost = () => { if (over) return; set(false); wait(); };
  const wait = () => {
    const turn = waiting = new AbortController();
    locks.request(LOCK, { signal: turn.signal }, hold).catch(() => { if (!turn.signal.aborted) lost(); });
  };
  const take = () => {
    // A window nobody has clicked in yet may not play sound: one that may keeps speaking.
    if (over || speaking || navigator.userActivation?.hasBeenActive === false) return;
    waiting?.abort();
    locks.request(LOCK, { steal: true }, hold).catch(lost);
  };
  set(false);
  wait();
  if (!popOut) for (const used of ["focus", "pointerup", "keyup"]) window.addEventListener(used, take);
  return () => {
    over = true;
    for (const used of ["focus", "pointerup", "keyup"]) window.removeEventListener(used, take);
    waiting?.abort();
    release?.();
    set(true);
  };
}
