import { SettingOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { onEvent } from "../realtime/gateway";

/**
 * How my captions look (T-1037; Microsoft Support "Use live captions in Microsoft Teams meetings", read 2026-12-28: "Customize your caption
 * font size and color, increase the number of lines displayed, and change the positioning of the captions in the meeting window.";
 * "Changes to your live caption settings will be reflected automatically."), kept on this device.
 */
export const CAPTION_STYLE_KEY = "bc.captions.style";
const SIZES = ["small", "medium", "large"] as const;
const COLORS = ["white", "yellow", "cyan"] as const;
const LINES = [2, 3, 5, 8] as const;
const PLACES = ["bottom", "top"] as const;
interface CaptionStyle { size: (typeof SIZES)[number]; color: (typeof COLORS)[number]; lines: (typeof LINES)[number]; place: (typeof PLACES)[number] }
const known = <T,>(all: readonly T[], value: unknown, otherwise: T): T => all.find((v) => v === value) ?? otherwise;
function readStyle(): CaptionStyle {
  let kept: Record<string, unknown> = {};
  try { kept = (JSON.parse(localStorage.getItem(CAPTION_STYLE_KEY) ?? "{}") ?? {}) as Record<string, unknown>; } catch { /* Not readable: as at first. */ }
  return { size: known(SIZES, kept.size, "medium"), color: known(COLORS, kept.color, "white"), lines: known(LINES, kept.lines, 3), place: known(PLACES, kept.place, "bottom") };
}

/** How long a caption line stays when three show at once; more lines stay longer, to be read back. */
const LINE_MS = 10_000;
const MOST_LINES = 8;

interface Line { sequence: number; text: string; at: number }

/**
 * CART captions (T-793; Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated captions)", read 2026-12-20):
 * what the meeting's captioner types, as it comes (`call.cart`), the last few lines over the meeting; each fades after a while. Shown once
 * I "Turn on live captions" ("CART captions display by default").
 */
export function CartCaptions({ callId, listen }: { callId: string;
  /** The call's own connection (T-1038), the only way for guests and people of other organisations; a caption that comes both ways shows once. */
  listen?: (add: (sequence: number, text: string) => void) => () => void }) {
  const { t } = useTranslation();
  const [lines, setLines] = useState<Line[]>([]);
  const [style, setStyleState] = useState(readStyle);
  const [styling, setStyling] = useState(false);
  const setStyle = (next: CaptionStyle) => {
    setStyleState(next);
    try { localStorage.setItem(CAPTION_STYLE_KEY, JSON.stringify(next)); } catch { /* Kept for this meeting only. */ }
  };
  const stay = LINE_MS * Math.max(1, style.lines / 3);
  useEffect(() => {
    const add = (sequence: number, text: string) => {
      const line = { sequence, text, at: Date.now() };
      // In the captioner's order; one sent again (same number) is shown once.
      setLines((shown) => [...shown.filter((l) => l.sequence !== line.sequence), line].sort((a, b) => a.sequence - b.sequence).slice(-MOST_LINES));
    };
    const stopEvents = onEvent((event) => {
      const payload = event.payload as { callId?: string; sequence?: number; text?: string } | null;
      if (event.type === "call.cart" && payload?.callId === callId && payload.text) add(payload.sequence ?? 0, payload.text);
    });
    const stopCall = listen?.(add);
    return () => { stopEvents(); stopCall?.(); };
  }, [callId, listen]);
  useEffect(() => {
    if (lines.length === 0) return undefined;
    const oldest = Math.min(...lines.map((l) => l.at));
    const timer = setTimeout(() => setLines((shown) => shown.filter((l) => Date.now() - l.at < stay)), Math.max(0, oldest + stay - Date.now()) + 50);
    return () => clearTimeout(timer);
  }, [lines, stay]);
  return <div className={`bc-call-captions bc-captions-${style.place} bc-captions-size-${style.size} bc-captions-color-${style.color}`}>
    <div className="bc-captions-lines" role="log" aria-live="polite" aria-label={t("call.cartCaptions")}>
      {lines.slice(-style.lines).map((l) => <p key={l.sequence}>{l.text}</p>)}
    </div>
    <button type="button" className="bc-captions-settings" aria-label={t("call.captionStyle")} title={t("call.captionStyle")} aria-expanded={styling}
      onClick={() => setStyling((open) => !open)}><SettingOutlined aria-hidden="true" /></button>
    {styling && <div className="bc-captions-style" role="group" aria-label={t("call.captionStyle")}
      onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); setStyling(false); } }}>
      <label>{t("call.rttSize")}
        <select value={style.size} onChange={(event) => setStyle({ ...style, size: event.target.value as CaptionStyle["size"] })}>
          {SIZES.map((size) => <option key={size} value={size}>{t(`call.rttSizes.${size}`)}</option>)}
        </select></label>
      <label>{t("call.rttColor")}
        <select value={style.color} onChange={(event) => setStyle({ ...style, color: event.target.value as CaptionStyle["color"] })}>
          {COLORS.map((color) => <option key={color} value={color}>{t(`call.captionColors.${color}`)}</option>)}
        </select></label>
      <label>{t("call.captionLines")}
        <select value={style.lines} onChange={(event) => setStyle({ ...style, lines: Number(event.target.value) as CaptionStyle["lines"] })}>
          {LINES.map((count) => <option key={count} value={count}>{count}</option>)}
        </select></label>
      <label>{t("call.captionPlace")}
        <select value={style.place} onChange={(event) => setStyle({ ...style, place: event.target.value as CaptionStyle["place"] })}>
          {PLACES.map((place) => <option key={place} value={place}>{t(`call.captionPlaces.${place}`)}</option>)}
        </select></label>
    </div>}
  </div>;
}
