import { forwardRef, useState } from "react";

/** A list pane's width in rem, kept on this device; null is the default (T-417, T-439). */
export const PANE_WIDTH_DEFAULT = 20;
export const PANE_WIDTH_MIN = 14;
export const PANE_WIDTH_MAX = 32;

export function usePaneWidth(storageKey: string): [number | null, (next: number | null) => void] {
  const [width, setWidthState] = useState<number | null>(() => {
    const kept = Number(localStorage.getItem(storageKey));
    return kept >= PANE_WIDTH_MIN && kept <= PANE_WIDTH_MAX ? kept : null;
  });
  const setWidth = (next: number | null) => {
    const value = next === null ? null : Math.min(PANE_WIDTH_MAX, Math.max(PANE_WIDTH_MIN, Math.round(next * 2) / 2));
    setWidthState(value);
    if (value === null) localStorage.removeItem(storageKey);
    else localStorage.setItem(storageKey, String(value));
  };
  return [width, setWidth];
}

/**
 * The divider beside a list pane (Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Move focus to pane
 * divider." Ctrl+Alt+Enter, "Return pane to the default width." Ctrl+Shift+Enter): dragged, moved with the arrows, Home and End,
 * reset by a double click. `pane` finds the list whose left edge the width is measured from.
 */
export const PaneDivider = forwardRef<HTMLDivElement, { className: string; label: string; width: number | null;
  onWidth: (next: number | null) => void; pane: () => HTMLElement | null | undefined }>(function PaneDivider({ className, label, width, onWidth, pane }, ref) {
  return <div ref={ref} className={className} role="separator" tabIndex={0} aria-orientation="vertical" aria-label={label}
    aria-valuemin={PANE_WIDTH_MIN} aria-valuemax={PANE_WIDTH_MAX} aria-valuenow={width ?? PANE_WIDTH_DEFAULT} title="Ctrl+Alt+Enter · Ctrl+Shift+Enter"
    onKeyDown={(event) => {
      const now = width ?? PANE_WIDTH_DEFAULT;
      const next = event.key === "ArrowLeft" ? now - 1 : event.key === "ArrowRight" ? now + 1
        : event.key === "Home" ? PANE_WIDTH_MIN : event.key === "End" ? PANE_WIDTH_MAX : null;
      if (next === null) return;
      event.preventDefault();
      onWidth(next);
    }}
    onDoubleClick={() => onWidth(null)}
    onPointerDown={(event) => {
      const list = pane();
      if (!list) return;
      event.preventDefault();
      const left = list.getBoundingClientRect().left;
      const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
      const move = (e: PointerEvent) => onWidth((e.clientX - left) / rem);
      const stop = () => { window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", stop); };
      window.addEventListener("pointermove", move);
      window.addEventListener("pointerup", stop);
    }} />;
});
