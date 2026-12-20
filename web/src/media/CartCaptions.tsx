import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { onEvent } from "../realtime/gateway";

/** How long a caption line stays, and how many show at once. */
const LINE_MS = 10_000;
const MAX_LINES = 3;

interface Line { sequence: number; text: string; at: number }

/**
 * CART captions (T-793; Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated captions)", read 2026-12-20):
 * what the meeting's captioner types, as it comes (`call.cart`), the last few lines over the meeting; each fades after a while. Shown once
 * I "Turn on live captions" ("CART captions display by default").
 */
export function CartCaptions({ callId }: { callId: string }) {
  const { t } = useTranslation();
  const [lines, setLines] = useState<Line[]>([]);
  useEffect(() => onEvent((event) => {
    const payload = event.payload as { callId?: string; sequence?: number; text?: string } | null;
    if (event.type !== "call.cart" || payload?.callId !== callId || !payload.text) return;
    const line = { sequence: payload.sequence ?? 0, text: payload.text, at: Date.now() };
    // In the captioner's order; one sent again (same number) is shown once.
    setLines((shown) => [...shown.filter((l) => l.sequence !== line.sequence), line].sort((a, b) => a.sequence - b.sequence).slice(-MAX_LINES));
  }), [callId]);
  useEffect(() => {
    if (lines.length === 0) return undefined;
    const oldest = Math.min(...lines.map((l) => l.at));
    const timer = setTimeout(() => setLines((shown) => shown.filter((l) => Date.now() - l.at < LINE_MS)), Math.max(0, oldest + LINE_MS - Date.now()) + 50);
    return () => clearTimeout(timer);
  }, [lines]);
  return <div className="bc-call-captions" role="log" aria-live="polite" aria-label={t("call.cartCaptions")}>
    {lines.map((l) => <p key={l.sequence}>{l.text}</p>)}
  </div>;
}
