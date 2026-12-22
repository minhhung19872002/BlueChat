import { useState, type KeyboardEvent, type PointerEvent } from "react";
import { useTranslation } from "react-i18next";

export interface TrendPoint { day: string; value: number }

/** A round number at or above the largest value, so the line has room and the axis reads easily. */
export function niceTop(largest: number): number {
  if (largest <= 4) return 4;
  const unit = 10 ** Math.floor(Math.log10(largest));
  return [1, 2, 4, 5, 10].map((step) => step * unit).find((top) => top >= largest)!;
}

/** One measure day by day (T-929): a line to point at or walk with the arrow keys, and the same numbers as a table. */
export function TrendChart({ label, points }: { label: string; points: TrendPoint[] }) {
  const { t, i18n } = useTranslation();
  const [at, setAt] = useState<number | null>(null);
  const day = new Intl.DateTimeFormat(i18n.language, { day: "numeric", month: "short", timeZone: "UTC" });
  const number = new Intl.NumberFormat(i18n.language);
  if (points.length < 2) return null;
  const last = points.length - 1;
  const top = niceTop(Math.max(...points.map((p) => p.value)));
  const x = (index: number) => (index / last) * 100;
  const y = (value: number) => 100 - (value / top) * 100;
  const show = (index: number) => day.format(new Date(`${points[index]!.day}T00:00:00Z`));
  const point = (event: PointerEvent<HTMLDivElement>) => {
    const box = event.currentTarget.getBoundingClientRect();
    if (box.width > 0) setAt(Math.min(last, Math.max(0, Math.round(((event.clientX - box.left) / box.width) * last))));
  };
  const walk = (event: KeyboardEvent) => {
    const from = at ?? last;
    const to = { ArrowLeft: from - 1, ArrowRight: from + 1, Home: 0, End: last }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    setAt(Math.min(last, Math.max(0, to)));
  };
  const here = at !== null && at <= last ? at : null;
  return <figure className="bc-trend">
    <figcaption>{label} <small>{t("admin.trend.utc")}</small></figcaption>
    <div className="bc-trend-body">
      <div className="bc-trend-scale" aria-hidden="true"><span>{number.format(top)}</span><span>{number.format(top / 2)}</span><span>0</span></div>
      <div className="bc-trend-plot" role="slider" tabIndex={0} aria-label={label} aria-valuemin={0} aria-valuemax={last} aria-valuenow={here ?? last}
        aria-valuetext={`${show(here ?? last)}: ${number.format(points[here ?? last]!.value)}`}
        onPointerMove={point} onPointerDown={point} onPointerLeave={() => setAt(null)} onFocus={() => setAt((now) => now ?? last)} onBlur={() => setAt(null)} onKeyDown={walk}>
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
          {[0, 50, 100].map((line) => <line key={line} className="bc-trend-grid" x1="0" x2="100" y1={line} y2={line} />)}
          <polyline className="bc-trend-line" points={points.map((p, index) => `${x(index)},${y(p.value)}`).join(" ")} />
        </svg>
        {here !== null && <>
          <span className="bc-trend-cross" style={{ insetInlineStart: `${x(here)}%` }} />
          <span className="bc-trend-dot" style={{ insetInlineStart: `${x(here)}%`, insetBlockStart: `${y(points[here]!.value)}%` }} />
          <span className="bc-trend-tip" data-side={x(here) > 50 ? "before" : "after"} style={{ insetInlineStart: `${x(here)}%` }}>
            <strong>{number.format(points[here]!.value)}</strong> {show(here)}</span>
        </>}
      </div>
      <div className="bc-trend-days" aria-hidden="true"><span>{show(0)}</span><span>{show(Math.round(last / 2))}</span><span>{show(last)}</span></div>
    </div>
    <details><summary>{t("admin.trend.table")}</summary>
      <div className="bc-trend-table"><table className="bc-admin-table"><thead><tr><th>{t("admin.trend.day")}</th><th>{label}</th></tr></thead>
        <tbody>{points.map((p, index) => <tr key={p.day}><td>{show(index)}</td><td>{number.format(p.value)}</td></tr>).reverse()}</tbody></table></div>
    </details>
  </figure>;
}
