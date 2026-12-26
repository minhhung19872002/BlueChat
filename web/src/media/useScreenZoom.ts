import { useCallback, useRef, useState } from "react";

const MAX_ZOOM = 3;

/** Zoom and pan on a shared screen I watch (T-158): 1 fits, up to 3×; the box it is in scrolls to pan. */
export function useScreenZoom() {
  const [zoom, setZoom] = useState(1);
  const box = useRef<HTMLDivElement | null>(null);
  // Pinch to zoom on a touchpad (T-826; Message Center MC1532242, updated 2026-11-24: "pinch-to-zoom using your touchpad",
  // "Existing zoom controls remain available"): browsers send a pinch as a wheel turn with Ctrl held. Not passive, so the page itself
  // does not zoom instead.
  const unpinch = useRef<(() => void) | null>(null);
  const attach = useCallback((node: HTMLDivElement | null) => {
    unpinch.current?.();
    unpinch.current = null;
    box.current = node;
    if (!node) return;
    const pinch = (event: WheelEvent) => {
      if (!event.ctrlKey) return;
      event.preventDefault();
      setZoom((z) => Math.min(MAX_ZOOM, Math.max(1, Math.round(z * Math.exp(-event.deltaY / 100) * 100) / 100)));
    };
    node.addEventListener("wheel", pinch, { passive: false });
    unpinch.current = () => node.removeEventListener("wheel", pinch);
  }, []);
  const zoomIn = useCallback(() => setZoom((z) => Math.min(MAX_ZOOM, z + 0.5)), []);
  const zoomOut = useCallback(() => setZoom((z) => Math.max(1, z - 0.5)), []);
  const fit = useCallback(() => setZoom(1), []);
  // From the keyboard (Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14): Alt+Shift+Plus / Minus / 0 zoom in,
  // out and back (T-384); Alt+Shift+arrows pan a zoomed screen (T-385).
  const onKey = useCallback((event: KeyboardEvent) => {
    if (!event.altKey || !event.shiftKey || event.ctrlKey || event.metaKey) return;
    const pan = { ArrowUp: [0, -1], ArrowDown: [0, 1], ArrowLeft: [-1, 0], ArrowRight: [1, 0] }[event.code];
    if (event.code === "Equal" || event.code === "NumpadAdd") zoomIn();
    else if (event.code === "Minus" || event.code === "NumpadSubtract") zoomOut();
    else if (event.code === "Digit0" || event.code === "Numpad0") fit();
    else if (pan && box.current) box.current.scrollBy({ left: pan[0]! * box.current.clientWidth * 0.2, top: pan[1]! * box.current.clientHeight * 0.2 });
    else return;
    event.preventDefault();
  }, [zoomIn, zoomOut, fit]);
  return { zoom, attach, zoomIn, zoomOut, fit, onKey, atMost: zoom >= MAX_ZOOM };
}
