import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";

/** The People panel's width in rem (T-755), remembered on this device. */
export const PANEL_MIN = 18;
export const PANEL_MAX = 48;
export const PANEL_DEFAULT = 22;
const KEY = "bc.callPanelWidth";

const clamp = (value: number) => Math.min(PANEL_MAX, Math.max(PANEL_MIN, Math.round(value * 2) / 2));

export function readPanelWidth(): number {
  const stored = Number(localStorage.getItem(KEY));
  return Number.isFinite(stored) && stored > 0 ? clamp(stored) : PANEL_DEFAULT;
}

/** The width and a setter that keeps it within bounds and remembers it. */
export function usePanelWidth(): [number, (value: number) => void] {
  const [width, setWidth] = useState(readPanelWidth);
  useEffect(() => {
    const changed = () => setWidth(readPanelWidth());
    window.addEventListener("storage", changed);
    return () => window.removeEventListener("storage", changed);
  }, []);
  return [width, (value: number) => {
    const next = clamp(value);
    localStorage.setItem(KEY, String(next));
    setWidth(next);
  }];
}

/**
 * The panel's inner edge and its Expand button (T-755; Microsoft Support "What's new in Microsoft Teams", Aug–Sep 2026, read 2026-12-20:
 * "Resize and expand the presenter panel in 'Manage what attendees see'"): drag the edge, or ←/→ on it (Home, End), double-click for the
 * default; Expand takes the widest size and Restore the one before.
 */
export function PanelSizer({ width, onWidth }: { width: number; onWidth: (value: number) => void }) {
  const { t } = useTranslation();
  const [before, setBefore] = useState(PANEL_DEFAULT);
  const expanded = width >= PANEL_MAX;
  // The panel sits at the inline end: towards the content (left in LTR, right in RTL) widens it.
  const towardsContent = () => (document.documentElement.dir === "rtl" ? -1 : 1);
  return <>
    <div className="bc-call-panel-edge" role="separator" tabIndex={0} aria-orientation="vertical" aria-label={t("call.panelWidth")}
      aria-valuemin={PANEL_MIN} aria-valuemax={PANEL_MAX} aria-valuenow={width}
      onKeyDown={(event) => {
        const step = event.key === "ArrowLeft" ? towardsContent() : event.key === "ArrowRight" ? -towardsContent() : 0;
        if (step) { event.preventDefault(); onWidth(width + step); }
        else if (event.key === "Home") { event.preventDefault(); onWidth(PANEL_MIN); }
        else if (event.key === "End") { event.preventDefault(); onWidth(PANEL_MAX); }
      }}
      onDoubleClick={() => onWidth(PANEL_DEFAULT)}
      onPointerDown={(event) => {
        event.preventDefault();
        const startX = event.clientX;
        const startWidth = width;
        const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
        const move = (next: PointerEvent) => onWidth(startWidth + ((startX - next.clientX) * towardsContent()) / rem);
        const up = () => { window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up); };
        window.addEventListener("pointermove", move);
        window.addEventListener("pointerup", up);
      }} />
    <button type="button" className="bc-call-panel-expand" aria-pressed={expanded}
      onClick={() => { if (expanded) onWidth(before); else { setBefore(width); onWidth(PANEL_MAX); } }}>
      {t(expanded ? "call.panelRestore" : "call.panelExpand")}</button>
  </>;
}
