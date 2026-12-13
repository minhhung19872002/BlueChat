import { ClearOutlined } from "@ant-design/icons";
import { useRef, useState, type PointerEvent } from "react";
import { useTranslation } from "react-i18next";
import { pens } from "../theme/tokens";
import { MARK_PENS, MARK_SCALE, type ScreenMark } from "./callConnection";
import "./ScreenMarks.css";

/** Strokes closer than this (in MARK_SCALE units) to the last point are not kept: they add nothing a viewer could see. */
const STEP = 25;

/**
 * Marks on a shared screen (T-366; Microsoft Support "What's new in Microsoft Teams", March 2026, read 2026-12-14: others can annotate a
 * single shared window). Laid over the picture at its own aspect ratio, so a point means the same place on everyone's screen. With
 * `onMark` it is a drawing surface: a pen to choose, a stroke per press of the pointer; with `onClear` the marks can be wiped.
 */
export function ScreenMarks({ marks, aspect, onMark, onClear }: {
  marks: ScreenMark[];
  /** The shared picture's width over its height. */
  aspect: number;
  onMark?: (id: string, color: number, points: number[]) => void;
  onClear?: () => void;
}) {
  const { t } = useTranslation();
  const [pen, setPen] = useState(0);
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
      onPointerDown={onMark ? (event) => { event.currentTarget.setPointerCapture?.(event.pointerId); setDrawing(at(event)); } : undefined}
      onPointerMove={onMark ? (event) => {
        if (!drawing) return;
        const [x, y] = at(event);
        const lastX = drawing[drawing.length - 2]!, lastY = drawing[drawing.length - 1]!;
        if (Math.abs(x - lastX) + Math.abs(y - lastY) >= STEP) setDrawing([...drawing, x, y]);
      } : undefined}
      onPointerUp={onMark ? finish : undefined} onPointerCancel={onMark ? () => setDrawing(null) : undefined}>
      {marks.map((mark) => <polyline key={`${mark.participant}-${mark.id}`} className="bc-mark" style={{ stroke: pens[mark.color % MARK_PENS] }} points={line(mark.points)} />)}
      {drawing && <polyline className="bc-mark" style={{ stroke: pens[pen] }} points={line(drawing.length === 2 ? [...drawing, ...drawing] : drawing)} />}
    </svg>
    {(onMark || onClear) && <div className="bc-marks-tools" role="toolbar" aria-label={t("call.marksTools")}>
      {onMark && Array.from({ length: MARK_PENS }, (_, index) => <button key={index} type="button" className="bc-marks-pen" style={{ background: pens[index] }}
        aria-pressed={pen === index} aria-label={t("call.marksPen", { number: index + 1 })} onClick={() => setPen(index)} />)}
      {onClear && <button type="button" className="bc-marks-clear" onClick={onClear}><ClearOutlined aria-hidden="true" />{t("call.marksClear")}</button>}
    </div>}
  </div>;
}
