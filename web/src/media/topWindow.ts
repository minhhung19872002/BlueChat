import { useCallback, useEffect, useRef, useState } from "react";
import { inDesktopApp } from "../desktop/bridge";
import { dressWindow, watchChildWindow, type ChildWindow } from "./childWindow";

/**
 * The call in a small window that stays on top of everything (T-1032; Microsoft Learn "Release notes for Microsoft Teams", 2026-11-04, read
 * 2026-12-28: "Keep calls visible in a separate window in Teams for the web" — when the tab of the call is left or hidden). It is the
 * browser's Document Picture-in-Picture window, drawn by this page. Chrome and Edge open it by themselves for a page using the microphone or
 * camera when its tab is left (the media session action below), if the person lets the site do so; a button opens it in any case.
 */
interface PictureInPicture { requestWindow(options?: { width?: number; height?: number }): Promise<Window> }

const pictureInPicture = (): PictureInPicture | null =>
  (window as unknown as { documentPictureInPicture?: PictureInPicture }).documentPictureInPicture ?? null;

/** The page in a browser that has such windows; the Windows app has no tabs to leave. */
export const canStayOnTop = (): boolean => pictureInPicture() !== null && !inDesktopApp();

export function useTopWindow(title: string) {
  const [child, setChild] = useState<ChildWindow | null>(null);
  const now = useRef<ChildWindow | null>(null);
  const asked = useRef(false);
  const alive = useRef(true);

  const close = useCallback(() => {
    if (now.current && !now.current.win.closed) now.current.win.close();
    now.current = null;
    setChild(null);
  }, []);

  const open = useCallback(async () => {
    if (now.current || asked.current) return;
    asked.current = true;
    try {
      const win = await pictureInPicture()?.requestWindow({ width: 380, height: 290 });
      if (!win) return;
      // The call ended while the browser opened it.
      if (!alive.current) { win.close(); return; }
      now.current = { win, root: dressWindow(win, title, "bc-call-top-window") };
      setChild(now.current);
    } catch { /* the browser or the person refuses it: the call goes on in its tab */ } finally {
      asked.current = false;
    }
  }, [title]);

  useEffect(() => {
    if (!canStayOnTop() || !("mediaSession" in navigator)) return;
    const action = "enterpictureinpicture" as MediaSessionAction;
    try { navigator.mediaSession.setActionHandler(action, () => void open()); } catch { return; /* not in this browser */ }
    return () => { try { navigator.mediaSession.setActionHandler(action, null); } catch { /* gone with the page */ } };
  }, [open]);

  useEffect(() => {
    if (!child) return;
    const stop = watchChildWindow(child, () => { if (now.current === child) now.current = null; setChild((shown) => (shown === child ? null : shown)); });
    // Back on the call's own tab, the small window has nothing to add.
    const back = () => { if (document.visibilityState === "visible") close(); };
    document.addEventListener("visibilitychange", back);
    return () => { stop(); document.removeEventListener("visibilitychange", back); };
  }, [child, close]);

  useEffect(() => { alive.current = true; return () => { alive.current = false; if (now.current && !now.current.win.closed) now.current.win.close(); now.current = null; }; }, []);

  return { child, open, close };
}
