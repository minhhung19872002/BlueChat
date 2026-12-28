import { EllipsisOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";

/**
 * The meeting controls I arrange myself (T-603; Microsoft Teams Blog "What's New in Microsoft Teams | August - September 2026", read
 * 2026-12-15: "Pin your most-used controls, unpin those you don't need" and "drag and drop them into the order that works for you";
 * "Leave has its own spot on the right"). Unpinned controls wait under "More"; the arrangement stays on this device for later calls.
 * Microphone, camera and leaving stay where they are, outside this list.
 */
export interface ControlArrangement { order: string[]; unpinned: string[]; /** Those of UNDER_MORE I put on the bar. */ pinned: string[] }

/** Used now and then: under "More" until I pin them (T-944), so the bar keeps to what everyone uses and fits a phone. */
export const UNDER_MORE = ["park", "lock", "consult", "captions", "rtt", "breakout", "options", "record", "timer", "notes", "health", "apps", "qa", "onTop",
  "restart", "endAll", "report", "add", "leaveAll"];

const KEY = "bc.call.controls";

export function readArrangement(): ControlArrangement {
  try {
    const kept = JSON.parse(localStorage.getItem(KEY) ?? "null") as Partial<ControlArrangement> | null;
    const strings = (value: unknown) => (Array.isArray(value) ? value.filter((x): x is string => typeof x === "string") : []);
    const unpinned = strings(kept?.unpinned);
    // Arranged before T-944, when every control was on the bar: what I left there stays there.
    return { order: strings(kept?.order), unpinned, pinned: kept && !kept.pinned ? UNDER_MORE.filter((k) => !unpinned.includes(k)) : strings(kept?.pinned) };
  } catch {
    return { order: [], unpinned: [], pinned: [] };
  }
}

function saveArrangement(arrangement: ControlArrangement) {
  if (arrangement.order.length + arrangement.unpinned.length + arrangement.pinned.length === 0) localStorage.removeItem(KEY);
  else localStorage.setItem(KEY, JSON.stringify(arrangement));
}

/** The keys in my order: those I placed first, in my order, then the others in their own order. */
export function arranged(keys: string[], order: string[]): string[] {
  const placed = order.filter((k) => keys.includes(k));
  return [...placed, ...keys.filter((k) => !placed.includes(k))];
}

/** Moves one key before another (dropping on it), or by one place (-1 earlier, +1 later). */
export function moved(keys: string[], key: string, target: string | number): string[] {
  const from = keys.indexOf(key);
  if (from < 0) return keys;
  const rest = keys.filter((k) => k !== key);
  const to = typeof target === "number" ? Math.min(rest.length, Math.max(0, from + target)) : rest.indexOf(target);
  if (to < 0) return keys;
  return [...rest.slice(0, to), key, ...rest.slice(to)];
}

export function ArrangedControls({ items }: { items: [string, ReactNode][] }) {
  const { t } = useTranslation();
  const [arrangement, setArrangement] = useState(readArrangement);
  const [more, setMore] = useState(false);
  const [arranging, setArranging] = useState(false);
  const menu = useRef<HTMLSpanElement>(null);
  // Closed by a click elsewhere or Esc, like other menus.
  useEffect(() => {
    if (!more) return;
    const outside = (event: PointerEvent) => { if (!menu.current?.contains(event.target as Node)) setMore(false); };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      setMore(false);
      menu.current?.querySelector("button")?.focus();
    };
    document.addEventListener("pointerdown", outside);
    document.addEventListener("keydown", escape);
    return () => { document.removeEventListener("pointerdown", outside); document.removeEventListener("keydown", escape); };
  }, [more]);
  const [dragging, setDragging] = useState<string | null>(null);
  const shown = items.filter(([, node]) => node !== false && node !== null && node !== undefined && node !== "");
  const nodes = new Map(shown);
  // Every control I could have, so a place kept for one missing now (say, recording) stays mine.
  const allKeys = items.map(([key]) => key);
  const order = arranged(allKeys, arrangement.order);
  const keys = order.filter((k) => nodes.has(k));
  const onBar = (key: string) => UNDER_MORE.includes(key) ? arrangement.pinned.includes(key) : !arrangement.unpinned.includes(key);
  const pinned = keys.filter(onBar);
  const unpinned = keys.filter((k) => !onBar(k));
  const change = (next: ControlArrangement) => { setArrangement(next); saveArrangement(next); };
  // Moving among what I see; controls not offered now keep their places after them.
  const move = (key: string, target: string | number) =>
    change({ ...arrangement, order: [...moved(keys, key, target), ...order.filter((k) => !keys.includes(k))] });
  const put = (list: string[], key: string, on: boolean) => on ? [...list.filter((k) => k !== key), key] : list.filter((k) => k !== key);
  const pin = (key: string, on: boolean) => change(UNDER_MORE.includes(key) ? { ...arrangement, pinned: put(arrangement.pinned, key, on) }
    : { ...arrangement, unpinned: put(arrangement.unpinned, key, !on) });
  // The whole row works, not only its picture; a report writes its form in the menu, everything else closes it.
  const choose = (key: string) => (event: React.MouseEvent<HTMLElement>) => {
    const target = event.target as HTMLElement;
    if (target.closest(".bc-call-more-name")) { event.currentTarget.querySelector("button")?.click(); return; }
    if (key !== "report" && target.closest("button")) setMore(false);
    // The form it opens is under it, often below the menu's edge.
    if (key === "report") { const row = event.currentTarget; requestAnimationFrame(() => row.scrollIntoView?.({ block: "nearest" })); }
  };

  return <>
    {pinned.map((key) => <span key={key} className={`bc-call-control-slot${dragging === key ? " bc-dragging" : ""}`} draggable data-control={key}
      onDragStart={(event) => { setDragging(key); event.dataTransfer?.setData("text/plain", key); }}
      onDragEnd={() => setDragging(null)}
      onDragOver={(event) => { if (dragging && dragging !== key) event.preventDefault(); }}
      onDrop={(event) => { event.preventDefault(); if (dragging && dragging !== key) move(dragging, key); setDragging(null); }}>
      {nodes.get(key)}
    </span>)}
    <span className="bc-call-control-more" ref={menu}>
      <button type="button" aria-expanded={more} aria-label={t("call.moreControls")} onClick={() => setMore((open) => !open)}>
        <EllipsisOutlined aria-hidden="true" /></button>
      {more && <div className="bc-call-more-panel" role="group" aria-label={t("call.moreControls")}>
        {unpinned.length > 0 && <div className="bc-call-more-unpinned">{unpinned.map((key) => <div key={key} className="bc-call-more-item" onClick={choose(key)}>
          {nodes.get(key)}<span className="bc-call-more-name" aria-hidden="true">{t(`call.control_${key}`)}</span></div>)}</div>}
        <button type="button" className="bc-call-more-reset" aria-expanded={arranging} onClick={() => setArranging((open) => !open)}>{t("call.arrangeControls")}</button>
        {arranging && <><ul aria-label={t("call.arrangeControls")}>
          {keys.map((key, index) => {
            const name = t(`call.control_${key}`);
            return <li key={key}>
              <label><input type="checkbox" checked={onBar(key)} onChange={(event) => pin(key, event.target.checked)} />{name}</label>
              <button type="button" disabled={index === 0} aria-label={t("call.moveControlEarlier", { name })} onClick={() => move(key, -1)}>↑</button>
              <button type="button" disabled={index === keys.length - 1} aria-label={t("call.moveControlLater", { name })} onClick={() => move(key, 1)}>↓</button>
            </li>;
          })}
        </ul>
        <button type="button" className="bc-call-more-reset" onClick={() => change({ order: [], unpinned: [], pinned: [] })}>{t("call.resetControls")}</button></>}
      </div>}
    </span>
  </>;
}
