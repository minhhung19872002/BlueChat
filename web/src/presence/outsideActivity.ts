/**
 * "Keep my current status when I'm active outside of Teams on the web" (T-894; Microsoft Support "Change your status in Microsoft Teams",
 * read 2026-12-22): turning it on asks the browser's permission; then using another app or tab keeps me from going Away. Built on the
 * browsers' Idle Detection API (Chromium only); kept on this device, because the permission is the browser's.
 */
const KEY = "bc.presence.outside";
export const OUTSIDE_CHANGED = "bc-presence-outside";

interface Detector extends EventTarget {
  userState: "active" | "idle" | null;
  screenState: "locked" | "unlocked" | null;
  start(options: { threshold: number; signal: AbortSignal }): Promise<void>;
}
interface DetectorType { new (): Detector; requestPermission(): Promise<"granted" | "denied"> }
const type = () => (window as unknown as { IdleDetector?: DetectorType }).IdleDetector;

export function outsideSupported(): boolean { return type() !== undefined; }

export function outsideOn(): boolean {
  try { return outsideSupported() && localStorage.getItem(KEY) === "on"; } catch { return false; }
}

/** Must be called from a click: the browser asks. False when the person (or the browser) refused. */
export async function setOutside(on: boolean): Promise<boolean> {
  if (on && (await type()?.requestPermission().catch(() => "denied")) !== "granted") return false;
  if (on) localStorage.setItem(KEY, "on"); else localStorage.removeItem(KEY);
  window.dispatchEvent(new Event(OUTSIDE_CHANGED));
  return true;
}

/** Tells whether the computer is in use, at once and on every change; null when it cannot tell (off, or permission taken back). */
export function watchOutside(threshold: number, tell: (inUse: boolean | null) => void): () => void {
  let stop = new AbortController();
  const begin = () => {
    stop.abort();
    stop = new AbortController();
    const { signal } = stop;
    const Type = type();
    if (!Type || !outsideOn()) { tell(null); return; }
    const detector = new Type();
    const read = () => { if (!signal.aborted) tell(detector.userState === "active" && detector.screenState !== "locked"); };
    detector.addEventListener("change", read);
    detector.start({ threshold, signal }).then(read).catch(() => { if (!signal.aborted) tell(null); });
  };
  begin();
  window.addEventListener(OUTSIDE_CHANGED, begin);
  return () => { stop.abort(); window.removeEventListener(OUTSIDE_CHANGED, begin); };
}
