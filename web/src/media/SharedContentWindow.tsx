import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { useTranslation } from "react-i18next";
import { inDesktopApp } from "../desktop/bridge";
import { openChildWindow, watchChildWindow, type ChildWindow } from "./childWindow";
import { TrackVideo } from "./TrackVideo";
import { useScreenZoom } from "./useScreenZoom";

/**
 * Shared content in a window of its own (T-984, docs/00 D146; Microsoft Support "Present content in Microsoft Teams meetings", read
 * 2026-12-26: "Expand your view by opening shared content in a separate window during your Teams meetings."; "When another presenter
 * shares content in the meeting window, select Open in new window"). The window is drawn by this page with the track already received.
 */
export interface SharedWindow extends ChildWindow { sharer: string }

/** Keys of the call that also work while the content's window is in front: mic, camera, hand, hang up, speaker, let people in. */
const CALL_KEYS = ["KeyM", "KeyO", "KeyK", "KeyH", "KeyU", "KeyY"];

/**
 * Not on a phone or tablet (no second window to put anywhere), nor in the Windows app, whose windows only open the server's own pages
 * (MainForm.cs, PopOutForm.cs: an empty window is refused).
 */
export function canOpenSharedWindow(): boolean {
  return !inDesktopApp() && !window.matchMedia?.("(hover: none) and (pointer: coarse)").matches;
}

/** The content windows open now, one per person sharing. They close with the share, the call and this page. */
export function useSharedWindows(sharing: string[]) {
  const [all, setAll] = useState<SharedWindow[]>([]);
  const [blocked, setBlocked] = useState(false);
  const sharingKey = sharing.join(",");
  const open = useMemo(() => all.filter((w) => sharingKey.split(",").includes(w.sharer)), [all, sharingKey]);
  // Whoever stopped sharing: their window goes, and stays gone if they share again.
  useEffect(() => { if (open.length !== all.length) setAll(open); }, [open, all]);
  const drawn = useRef<SharedWindow[]>([]);
  useEffect(() => {
    drawn.current.filter((w) => !all.includes(w) && !w.win.closed && !all.some((other) => other.win === w.win)).forEach((w) => w.win.close());
    drawn.current = all;
    const stops = all.map((w) => watchChildWindow(w, () => setAll((now) => now.filter((x) => x !== w))));
    // Reloading or leaving this page: nobody would draw into them any more.
    const leaving = () => all.forEach((w) => w.win.close());
    window.addEventListener("pagehide", leaving);
    return () => { stops.forEach((stop) => stop()); window.removeEventListener("pagehide", leaving); };
  }, [all]);
  useEffect(() => () => { drawn.current.forEach((w) => { if (!w.win.closed) w.win.close(); }); drawn.current = []; }, []);
  const show = useCallback((sharer: string, title: string) => {
    const child = openChildWindow(`bc-shared-${sharer}`, title, "bc-share-window",
      Math.min(1280, Math.round(window.screen.availWidth * 0.8)) || 1280, Math.min(760, Math.round(window.screen.availHeight * 0.8)) || 760);
    setBlocked(child === null);
    if (child) setAll((now) => [...now.filter((w) => w.sharer !== sharer), { ...child, sharer }]);
  }, []);
  const back = useCallback((sharer: string) => setAll((now) => now.filter((w) => w.sharer !== sharer)), []);
  const forgetBlocked = useCallback(() => setBlocked(false), []);
  return { open, show, back, blocked, forgetBlocked };
}

/** What a content window shows: the picture with what lies over it (watermark, marks), its zoom, and the way back. */
export function SharedContentWindow({ shared, track, name, over, onBack }: { shared: SharedWindow; track: MediaStreamTrack | undefined; name: string;
  /** Drawn over the picture, moving with it: the meeting's watermark and the marks. */
  over?: ReactNode; onBack: () => void }) {
  const { t } = useTranslation();
  const { zoom, attach, zoomIn, zoomOut, fit, onKey, atMost } = useScreenZoom();
  const { win, root } = shared;
  const title = t("call.screenOf", { name });
  useEffect(() => { win.document.title = title; }, [win, title]);
  useEffect(() => {
    const pressed = (event: KeyboardEvent) => {
      onKey(event);
      if (!event.ctrlKey || !event.shiftKey || !CALL_KEYS.includes(event.code)) return;
      // The call's own keys are heard by the meeting window.
      if (!window.dispatchEvent(new KeyboardEvent("keydown", { code: event.code, key: event.key, ctrlKey: true, shiftKey: true, altKey: event.altKey,
        metaKey: event.metaKey, cancelable: true }))) event.preventDefault();
    };
    win.addEventListener("keydown", pressed);
    return () => win.removeEventListener("keydown", pressed);
  }, [win, onKey]);
  return createPortal(<main className="bc-share-window-main" aria-label={title}>
    <div className="bc-call-screen-scroll" data-zoomed={zoom > 1} ref={attach}>
      <div className="bc-call-screen-picture" style={{ inlineSize: `${zoom * 100}%`, blockSize: `${zoom * 100}%` }}>
        {track ? <TrackVideo track={track} label={title} muted /> : <p className="bc-share-window-wait" role="status">{t("call.shareWindowWait")}</p>}
        {track && over}
      </div>
    </div>
    <footer className="bc-share-window-bar">
      <h1>{title}</h1>
      <div role="group" aria-label={t("call.zoom")}>
        <button type="button" aria-label={t("call.zoomOut")} disabled={zoom <= 1} onClick={zoomOut}>−</button>
        <span role="status">{Math.round(zoom * 100)}%</span>
        <button type="button" aria-label={t("call.zoomIn")} disabled={atMost} onClick={zoomIn}>+</button>
        {zoom > 1 && <button type="button" onClick={fit}>{t("call.zoomFit")}</button>}
      </div>
      <button type="button" onClick={onBack}>{t("call.shareWindowBack")}</button>
    </footer>
  </main>, root);
}
