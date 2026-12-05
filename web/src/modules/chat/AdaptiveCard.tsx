import { Fragment, useState, type ReactNode } from "react";
import "./AdaptiveCard.css";

/**
 * BlueChat's own Adaptive Cards renderer (spec §8.1, docs/00 D48) for the subset the server stores: TextBlock, Image,
 * Container, ColumnSet/Column, FactSet, ActionSet; Action.OpenUrl, Action.ShowCard, Action.ToggleVisibility. Everything is
 * built as React elements (no HTML from the card); TextBlock text takes the card format's small Markdown: **bold**,
 * _italic_, [links](https://…), "- " and "1. " lists, line breaks.
 */
type Json = Record<string, unknown>;
type Element = Json & { type: string; id?: string; isVisible?: boolean; separator?: boolean; spacing?: string };
type Action = Json & { type: string; title?: string };

const str = (v: unknown): string => (typeof v === "string" ? v : "");
const list = <T,>(v: unknown): T[] => (Array.isArray(v) ? (v as T[]) : []);

export function AdaptiveCard({ card }: { card: Json }) {
  // Elements shown or hidden by Action.ToggleVisibility, by id: true shown, false hidden.
  const [overrides, setOverrides] = useState<Record<string, boolean>>({});
  const visible = (e: Element): boolean => (e.id !== undefined && e.id in overrides ? overrides[e.id] === true : e.isVisible !== false);
  const toggle = (targets: unknown[]) => setOverrides((current) => {
    const next = { ...current };
    for (const t of targets) {
      const id = typeof t === "string" ? t : str((t as Json).elementId);
      const wanted = typeof t === "object" && t !== null && typeof (t as Json).isVisible === "boolean" ? (t as Json).isVisible as boolean : undefined;
      const now = id in next ? next[id] : !isInitiallyHidden(card, id);
      next[id] = wanted ?? !now;
    }
    return next;
  });
  return <div className="bc-card" role="group"><CardBody card={card} visible={visible} toggle={toggle} /></div>;
}

/** Whether the element with this id starts hidden (isVisible: false) anywhere in the card. */
function isInitiallyHidden(node: unknown, id: string): boolean {
  if (Array.isArray(node)) return node.some((n) => isInitiallyHidden(n, id));
  if (typeof node !== "object" || node === null) return false;
  const o = node as Json;
  if (o.id === id) return o.isVisible === false;
  return Object.values(o).some((v) => typeof v === "object" && isInitiallyHidden(v, id));
}

interface Ctx { visible: (e: Element) => boolean; toggle: (targets: unknown[]) => void }

function CardBody({ card, visible, toggle }: { card: Json } & Ctx) {
  const [shown, setShown] = useState<number | null>(null);
  const actions = list<Action>(card.actions);
  return <>
    <Elements items={list<Element>(card.body)} visible={visible} toggle={toggle} />
    {actions.length > 0 && <Actions actions={actions} shown={shown} setShown={setShown} toggle={toggle} />}
    {shown !== null && actions[shown]?.type === "Action.ShowCard" && <div className="bc-card-shown">
      <CardBody card={actions[shown].card as Json} visible={visible} toggle={toggle} /></div>}
  </>;
}

function Elements({ items, visible, toggle }: { items: Element[] } & Ctx) {
  return <>{items.map((e, i) => visible(e)
    ? <div key={e.id ?? i} className={`bc-card-el${e.separator ? " is-separated" : ""} spacing-${e.spacing ?? "default"}`}>
      <ElementView e={e} visible={visible} toggle={toggle} /></div>
    : null)}</>;
}

function ElementView({ e, visible, toggle }: { e: Element } & Ctx): ReactNode {
  switch (e.type) {
    case "TextBlock":
      return <div className={["bc-card-text", `size-${str(e.size) || "default"}`, `weight-${str(e.weight) || "default"}`, `color-${str(e.color) || "default"}`,
        e.isSubtle ? "is-subtle" : "", e.wrap === false ? "no-wrap" : "", `align-${str(e.horizontalAlignment) || "left"}`].join(" ")}>
        <Markdown text={str(e.text)} /></div>;
    case "Image":
      return <img className={`bc-card-image size-${str(e.size) || "auto"} align-${str(e.horizontalAlignment) || "left"}`} src={str(e.url)} alt={str(e.altText)}
        loading="lazy" referrerPolicy="no-referrer" />;
    case "Container":
      return <div className={`bc-card-container style-${str(e.style) || "default"}`}><Elements items={list<Element>(e.items)} visible={visible} toggle={toggle} /></div>;
    case "ColumnSet":
      return <div className="bc-card-columns">{list<Json>(e.columns).map((c, i) => {
        const width = c.width;
        const flex = typeof width === "number" ? `${width} 1 0` : width === "auto" ? "0 0 auto" : "1 1 0";
        return <div key={i} className="bc-card-column" style={{ flex }}><Elements items={list<Element>(c.items)} visible={visible} toggle={toggle} /></div>;
      })}</div>;
    case "FactSet":
      return <dl className="bc-card-facts">{list<Json>(e.facts).map((f, i) => <Fragment key={i}><dt>{str(f.title)}</dt><dd><Markdown text={str(f.value)} /></dd></Fragment>)}</dl>;
    case "ActionSet":
      return <InlineActions actions={list<Action>(e.actions)} visible={visible} toggle={toggle} />;
    default:
      return null;
  }
}

function InlineActions({ actions, visible, toggle }: { actions: Action[] } & Ctx) {
  const [shown, setShown] = useState<number | null>(null);
  return <>
    <Actions actions={actions} shown={shown} setShown={setShown} toggle={toggle} />
    {shown !== null && actions[shown]?.type === "Action.ShowCard" && <div className="bc-card-shown">
      <CardBody card={actions[shown].card as Json} visible={visible} toggle={toggle} /></div>}
  </>;
}

function Actions({ actions, shown, setShown, toggle }: { actions: Action[]; shown: number | null; setShown: (i: number | null) => void;
  toggle: (targets: unknown[]) => void }) {
  return <div className="bc-card-actions">{actions.map((a, i) => {
    if (a.type === "Action.OpenUrl") {
      return <a key={i} className="bc-card-action" href={str(a.url)} target="_blank" rel="noopener noreferrer">{str(a.title) || str(a.url)}</a>;
    }
    if (a.type === "Action.ShowCard") {
      return <button key={i} type="button" className="bc-card-action" aria-expanded={shown === i} onClick={() => setShown(shown === i ? null : i)}>{str(a.title)}</button>;
    }
    if (a.type === "Action.ToggleVisibility") {
      return <button key={i} type="button" className="bc-card-action" onClick={() => toggle(list<unknown>(a.targetElements))}>{str(a.title)}</button>;
    }
    return null;
  })}</div>;
}

/** The card format's Markdown subset, as elements. */
export function Markdown({ text }: { text: string }) {
  const lines = text.split(/\r?\n/);
  const blocks: ReactNode[] = [];
  let items: { ordered: boolean; content: string[] } | null = null;
  const flush = () => {
    if (!items) return;
    const children = items.content.map((c, i) => <li key={i}>{inline(c)}</li>);
    blocks.push(items.ordered ? <ol key={blocks.length}>{children}</ol> : <ul key={blocks.length}>{children}</ul>);
    items = null;
  };
  for (const line of lines) {
    const bullet = /^\s*[-*] (.*)$/.exec(line);
    const number = /^\s*\d+\. (.*)$/.exec(line);
    if (bullet || number) {
      const ordered = !!number;
      if (!items || items.ordered !== ordered) { flush(); items = { ordered, content: [] }; }
      items.content.push((bullet ?? number)![1] ?? "");
      continue;
    }
    flush();
    blocks.push(<span key={blocks.length} className="bc-card-line">{inline(line)}</span>);
  }
  flush();
  return <>{blocks}</>;
}

function inline(text: string): ReactNode[] {
  const out: ReactNode[] = [];
  const pattern = /\*\*(.+?)\*\*|_(.+?)_|\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g;
  let last = 0;
  for (let m = pattern.exec(text); m; m = pattern.exec(text)) {
    if (m.index > last) out.push(text.slice(last, m.index));
    if (m[1] !== undefined) out.push(<strong key={m.index}>{m[1]}</strong>);
    else if (m[2] !== undefined) out.push(<em key={m.index}>{m[2]}</em>);
    else out.push(<a key={m.index} href={m[4]} target="_blank" rel="noopener noreferrer">{m[3]}</a>);
    last = m.index + m[0].length;
  }
  if (last < text.length) out.push(text.slice(last));
  return out;
}
