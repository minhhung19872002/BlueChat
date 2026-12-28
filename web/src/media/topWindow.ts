import { useCallback, useEffect, useRef, useState } from "react";
import { hostKeepsCallOnTop, inDesktopApp, onHost } from "../desktop/bridge";
import { dressWindow, openChildWindow, watchChildWindow, type ChildWindow } from "./childWindow";

/**
 * The call in a small window that stays on top of everything (T-1032; Microsoft Learn "Release notes for Microsoft Teams", 2026-11-04, read
 * 2026-12-28: "Keep calls visible in a separate window in Teams for the web" — when the tab of the call is left or hidden). It is the
 * browser's Document Picture-in-Picture window, drawn by this page. Chrome and Edge open it by themselves for a page using the microphone or
 * camera when its tab is left (the media session action below), if the person lets the site do so; a button opens it in any case. The Windows
 * app has no such browser window: it gives an empty one that it keeps on top (T-1034), when its own window is minimised or hidden in the tray.
 */
interface PictureInPicture { requestWindow(options?: { width?: number; height?: number }): Promise<Window> }

const pictureInPicture = (): PictureInPicture | null =>
  (window as unknown as { documentPictureInPicture?: PictureInPicture }).documentPictureInPicture ?? null;

/** The page in a browser that has such windows, or in the Windows app since 1.11.0. */
export const canStayOnTop = (): boolean => inDesktopApp() ? hostKeepsCallOnTop() : pictureInPicture() !== null;

/** DrawnForm.cs knows the small window by this name. */
const HOST_WINDOW = "bc-call-top";
const LOOK = "bc-call-top-window";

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
      if (inDesktopApp()) {
        const opened = openChildWindow(HOST_WINDOW, title, LOOK, 380, 290);
        if (opened) { now.current = opened; setChild(opened); }
        return;
      }
      const win = await pictureInPicture()?.requestWindow({ width: 380, height: 290 });
      if (!win) return;
      // The call ended while the browser opened it.
      if (!alive.current) { win.close(); return; }
      now.current = { win, root: dressWindow(win, title, LOOK) };
      setChild(now.current);
    } catch { /* the browser or the person refuses it: the call goes on in its tab */ } finally {
      asked.current = false;
    }
  }, [title]);

  useEffect(() => {
    if (!canStayOnTop()) return;
    if (inDesktopApp()) return onHost((message) => { if (message.type === "windowHidden") { if (message.on) void open(); else close(); } });
    if (!("mediaSession" in navigator)) return;
    const action = "enterpictureinpicture" as MediaSessionAction;
    try { navigator.mediaSession.setActionHandler(action, () => void open()); } catch { return; /* not in this browser */ }
    return () => { try { navigator.mediaSession.setActionHandler(action, null); } catch { /* gone with the page */ } };
  }, [open, close]);

  useEffect(() => {
    if (!child) return;
    const stop = watchChildWindow(child, () => { if (now.current === child) now.current = null; setChild((shown) => (shown === child ? null : shown)); });
    // Back on the call's own tab, the small window has nothing to add.
    const back = () => { if (document.visibilityState === "visible") close(); };
    document.addEventListener("visibilitychange", back);
    // The app's window does not go with the page that drew it.
    window.addEventListener("pagehide", close);
    return () => { stop(); document.removeEventListener("visibilitychange", back); window.removeEventListener("pagehide", close); };
  }, [child, close]);

  useEffect(() => { alive.current = true; return () => { alive.current = false; if (now.current && !now.current.win.closed) now.current.win.close(); now.current = null; }; }, []);

  return { child, open, close };
}
