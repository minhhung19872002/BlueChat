import { ClearOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type PointerEvent } from "react";
import { useTranslation } from "react-i18next";
import { pens } from "../theme/tokens";
import { MARK_PENS, MARK_SCALE, type ScreenMark } from "./callConnection";
import "./ScreenMarks.css";

/** Strokes closer than this (in MARK_SCALE units) to the last point are not kept: they add nothing a viewer could see. */
const STEP = 25;
/** How long the laser pointer's trail stays before it fades (T-789). */
const TRAIL_MS = 1000;

/**
 * Marks on a shared screen (T-366; Microsoft Support "What's new in Microsoft Teams", March 2026, read 2026-12-14: others can annotate a
 * single shared window). Laid over the picture at its own aspect ratio, so a point means the same place on everyone's screen. With
 * `onMark` it is a drawing surface: a pen to choose, a stroke per press of the pointer; with `onClear` the marks can be wiped.
 */
/** No pointers: one object, so the trail effect does not run on every render. */
const NO_LASERS: Record<string, { x: number; y: number; color?: number }> = {};

export function ScreenMarks({ marks, aspect, onMark, onClear, lasers = NO_LASERS, onPoint }: {
  marks: ScreenMark[];
  /** Laser pointers to show (T-789), by person. */
  lasers?: Record<string, { x: number; y: number; color?: number }>;
  /** With it, a laser pointer to choose instead of a pen: where I point goes to everyone, in the pen's colour; nothing is kept. */
  onPoint?: (at: [number, number] | null, color: number) => void;
  /** The shared picture's width over its height. */
  aspect: number;
  onMark?: (id: string, color: number, points: number[]) => void;
  onClear?: () => void;
}) {
  const { t } = useTranslation();
  const [pen, setPen] = useState(0);
  // Microsoft Support "Laser point or draw on PowerPoint slides in Microsoft Teams meetings" (T-789): a laser pointer beside the pens.
  const [laser, setLaser] = useState(false);
  const lastPoint = useRef(0);
  const point = (event: PointerEvent<SVGSVGElement>) => {
    const now = Date.now();
    if (now - lastPoint.current < 50) return;
    lastPoint.current = now;
    onPoint?.(at(event), pen);
  };
  // "temporary marks"; "they will all be visible at the same time and then fade away together": a short trail behind each pointer.
  const [trails, setTrails] = useState<Record<string, { x: number; y: number; at: number; color: number }[]>>({});
  useEffect(() => {
    const now = Date.now();
    setTrails((current) => {
      if (Object.keys(lasers).length === 0 && Object.keys(current).length === 0) return current;
      const next: typeof current = {};
      for (const [who, spot] of Object.entries(lasers)) {
        const past = (current[who] ?? []).filter((p) => now - p.at < TRAIL_MS);
        const last = past[past.length - 1];
        next[who] = last && last.x === spot.x && last.y === spot.y ? past : [...past, { x: spot.x, y: spot.y, at: now, color: spot.color ?? 0 }];
      }
      for (const [who, past] of Object.entries(current)) if (!next[who]) {
        const left = past.filter((p) => now - p.at < TRAIL_MS);
        if (left.length) next[who] = left;
      }
      return next;
    });
  }, [lasers]);
  const trailing = Object.keys(trails).length > 0;
  useEffect(() => {
    if (!trailing) return;
    const timer = window.setInterval(() => setTrails((current) => {
      const now = Date.now();
      const next: typeof current = {};
      for (const [who, past] of Object.entries(current)) {
        const left = past.filter((p) => now - p.at < TRAIL_MS);
        if (left.length) next[who] = left;
      }
      return next;
    }), 100);
    return () => window.clearInterval(timer);
  }, [trailing]);
  const [drawing, setDrawing] = useState<number[] | null>(null);
  const surface = useRef<SVGSVGElement>(null);
  const at = (event: PointerEvent<SVGSVGElement>): [number, number] => {
    const box = surface.current!.getBoundingClientRect();
    const clamp = (value: number) => Math.round(Math.min(MARK_SCALE, Math.max(0, value * MARK_SCALE)));
    return [clamp((event.clientX - box.left) / box.width), clamp((event.clientY - box.top) / box.height)];
  };
  const finish = () => {
    if (drawing && drawing.length >= 2) onMark?.(crypto.randomUUID().replaceAll("-", ""), pen, drawing.length === 2 ? [...drawing, ...drawing] : drawing);
    setDrawing(null);
  };
  const line = (points: number[]) => points.reduce((text, value, index) => text + (index % 2 === 0 ? `${index ? " " : ""}${value}` : `,${value}`), "");
  return <div className="bc-marks" style={{ ["--bc-marks-aspect" as string]: String(aspect) }}>
    <svg ref={surface} className={onMark ? "bc-marks-surface is-drawing" : "bc-marks-surface"} viewBox={`0 0 ${MARK_SCALE} ${MARK_SCALE}`}
      preserveAspectRatio="none" role={onMark ? "img" : undefined} aria-label={onMark ? t("call.marksSurface") : undefined} aria-hidden={onMark ? undefined : true}
      onPointerDown={onMark && !laser ? (event) => { event.currentTarget.setPointerCapture?.(event.pointerId); setDrawing(at(event)); } : undefined}
      onPointerLeave={laser ? () => onPoint?.(null, pen) : undefined}
      onPointerMove={laser ? point : onMark ? (event) => {
        if (!drawing) return;
        const [x, y] = at(event);
        const lastX = drawing[drawing.length - 2]!, lastY = drawing[drawing.length - 1]!;
        if (Math.abs(x - lastX) + Math.abs(y - lastY) >= STEP) setDrawing([...drawing, x, y]);
      } : undefined}
      onPointerUp={onMark ? finish : undefined} onPointerCancel={onMark ? () => setDrawing(null) : undefined}>
      {marks.map((mark) => <polyline key={`${mark.participant}-${mark.id}`} className="bc-mark" style={{ stroke: pens[mark.color % MARK_PENS] }} points={line(mark.points)} />)}
      {drawing && <polyline className="bc-mark" style={{ stroke: pens[pen] }} points={line(drawing.length === 2 ? [...drawing, ...drawing] : drawing)} />}
      {Object.entries(trails).map(([who, past]) => <polyline key={`trail-${who}`} className="bc-laser-trail" style={{ stroke: pens[past[0]!.color % MARK_PENS] }}
        points={line(past.flatMap((p) => [p.x, p.y]))} />)}
      {Object.entries(lasers).map(([who, spot]) => <ellipse key={who} className="bc-laser" style={{ fill: pens[(spot.color ?? 0) % MARK_PENS] }}
        cx={spot.x} cy={spot.y} rx={70} ry={70 * aspect} />)}
    </svg>
    {(onMark || onClear) && <div className="bc-marks-tools" role="toolbar" aria-label={t("call.marksTools")}>
      {onMark && Array.from({ length: MARK_PENS }, (_, index) => <button key={index} type="button" className="bc-marks-pen" style={{ background: pens[index] }}
        aria-pressed={pen === index} aria-label={t("call.marksPen", { number: index + 1 })} onClick={() => setPen(index)} />)}
      {onMark && onPoint && <button type="button" className="bc-marks-laser" aria-pressed={laser} onClick={() => { if (laser) onPoint(null, pen); setLaser(!laser); }}>
        {t("call.laserPointer")}</button>}
      {onClear && <button type="button" className="bc-marks-clear" onClick={onClear}><ClearOutlined aria-hidden="true" />{t("call.marksClear")}</button>}
    </div>}
  </div>;
}
