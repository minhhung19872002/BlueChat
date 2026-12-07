import { Fragment, useId, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import "./AdaptiveCard.css";

/**
 * BlueChat's own Adaptive Cards renderer (spec §8.1, docs/00 D48) for the subset the server stores: TextBlock, Image,
 * Container, ColumnSet/Column, FactSet, ActionSet; Action.OpenUrl, Action.ShowCard, Action.ToggleVisibility. Everything is
 * built as React elements (no HTML from the card); TextBlock text takes the card format's small Markdown: **bold**,
 * _italic_, [links](https://…), "- " and "1. " lists, line breaks. A bot's card (T-212) also has inputs (Input.Text, Input.Number,
 * Input.Date, Input.Toggle, Input.ChoiceSet) and Action.Execute / Action.Submit, which send the inputs and the action's data back to
 * the bot through `onAction`.
 */
type Json = Record<string, unknown>;
type Element = Json & { type: string; id?: string; isVisible?: boolean; separator?: boolean; spacing?: string };
type Action = Json & { type: string; title?: string };

const str = (v: unknown): string => (typeof v === "string" ? v : "");
const list = <T,>(v: unknown): T[] => (Array.isArray(v) ? (v as T[]) : []);

/** What an Action.Execute or Action.Submit sends: the action, its data, and the card's input values by id. */
export interface CardAction { type: "Action.Execute" | "Action.Submit"; verb?: string; data?: unknown; inputs: Record<string, string> }

export function AdaptiveCard({ card, onAction }: { card: Json; onAction?: (action: CardAction) => Promise<unknown> }) {
  const { t } = useTranslation();
  // Input values the person changed, by input id; the others keep the card's own value.
  const [values, setValues] = useState<Record<string, string>>({});
  const [missing, setMissing] = useState<string[]>([]);
  const [status, setStatus] = useState<"sending" | "sent" | "failed" | null>(null);
  const setValue = (id: string, value: string) => setValues((current) => ({ ...current, [id]: value }));
  const submit = (a: Action) => {
    if (!onAction) return;
    const inputs: Record<string, string> = {};
    const required: string[] = [];
    if (a.associatedInputs !== "none") {
      for (const input of cardInputs(card)) {
        const id = str(input.id);
        inputs[id] = values[id] ?? initialValue(input);
        if (input.isRequired === true && !inputs[id]) required.push(id);
      }
    }
    setMissing(required);
    if (required.length > 0) return;
    setStatus("sending");
    onAction({ type: a.type as CardAction["type"], verb: typeof a.verb === "string" ? a.verb : undefined, data: a.data, inputs })
      .then(() => setStatus("sent"), () => setStatus("failed"));
  };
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
  const form: Form = { values, setValue, missing, submit: onAction ? submit : undefined };
  return <div className="bc-card" role="group"><CardBody card={card} visible={visible} toggle={toggle} form={form} />
    {status && <p className="bc-card-status" role="status">{t(`chat.cardAction.${status}`)}</p>}</div>;
}

/** Every input of the card, the shown and the folded (Action.ShowCard) parts. */
function cardInputs(node: unknown): Element[] {
  if (Array.isArray(node)) return node.flatMap(cardInputs);
  if (typeof node !== "object" || node === null) return [];
  const o = node as Json;
  const own = typeof o.type === "string" && o.type.startsWith("Input.") && typeof o.id === "string" ? [o as Element] : [];
  return [...own, ...Object.values(o).filter((v) => typeof v === "object").flatMap(cardInputs)];
}

/** An input's value before the person changes it, as the bot gets it back. */
function initialValue(e: Element): string {
  if (e.type === "Input.Toggle") return str(e.value) === (str(e.valueOn) || "true") ? str(e.valueOn) || "true" : str(e.valueOff) || "false";
  return typeof e.value === "number" ? String(e.value) : str(e.value);
}

/** Whether the element with this id starts hidden (isVisible: false) anywhere in the card. */
function isInitiallyHidden(node: unknown, id: string): boolean {
  if (Array.isArray(node)) return node.some((n) => isInitiallyHidden(n, id));
  if (typeof node !== "object" || node === null) return false;
  const o = node as Json;
  if (o.id === id) return o.isVisible === false;
  return Object.values(o).some((v) => typeof v === "object" && isInitiallyHidden(v, id));
}

interface Form { values: Record<string, string>; setValue: (id: string, value: string) => void; missing: string[]; submit?: (a: Action) => void }
interface Ctx { visible: (e: Element) => boolean; toggle: (targets: unknown[]) => void; form: Form }

function CardBody({ card, visible, toggle, form }: { card: Json } & Ctx) {
  const [shown, setShown] = useState<number | null>(null);
  const actions = list<Action>(card.actions);
  return <>
    <Elements items={list<Element>(card.body)} visible={visible} toggle={toggle} form={form} />
    {actions.length > 0 && <Actions actions={actions} shown={shown} setShown={setShown} toggle={toggle} form={form} />}
    {shown !== null && actions[shown]?.type === "Action.ShowCard" && <div className="bc-card-shown">
      <CardBody card={actions[shown].card as Json} visible={visible} toggle={toggle} form={form} /></div>}
  </>;
}

function Elements({ items, visible, toggle, form }: { items: Element[] } & Ctx) {
  return <>{items.map((e, i) => visible(e)
    ? <div key={e.id ?? i} className={`bc-card-el${e.separator ? " is-separated" : ""} spacing-${e.spacing ?? "default"}`}>
      <ElementView e={e} visible={visible} toggle={toggle} form={form} /></div>
    : null)}</>;
}

function ElementView({ e, visible, toggle, form }: { e: Element } & Ctx): ReactNode {
  if (e.type.startsWith("Input.")) return <InputView e={e} form={form} />;
  switch (e.type) {
    case "TextBlock":
      return <div className={["bc-card-text", `size-${str(e.size) || "default"}`, `weight-${str(e.weight) || "default"}`, `color-${str(e.color) || "default"}`,
        e.isSubtle ? "is-subtle" : "", e.wrap === false ? "no-wrap" : "", `align-${str(e.horizontalAlignment) || "left"}`].join(" ")}>
        <Markdown text={str(e.text)} /></div>;
    case "Image":
      return <img className={`bc-card-image size-${str(e.size) || "auto"} align-${str(e.horizontalAlignment) || "left"}`} src={str(e.url)} alt={str(e.altText)}
        loading="lazy" referrerPolicy="no-referrer" />;
    case "Container":
      return <div className={`bc-card-container style-${str(e.style) || "default"}`}><Elements items={list<Element>(e.items)} visible={visible} toggle={toggle} form={form} /></div>;
    case "ColumnSet":
      return <div className="bc-card-columns">{list<Json>(e.columns).map((c, i) => {
        const width = c.width;
        const flex = typeof width === "number" ? `${width} 1 0` : width === "auto" ? "0 0 auto" : "1 1 0";
        return <div key={i} className="bc-card-column" style={{ flex }}><Elements items={list<Element>(c.items)} visible={visible} toggle={toggle} form={form} /></div>;
      })}</div>;
    case "FactSet":
      return <dl className="bc-card-facts">{list<Json>(e.facts).map((f, i) => <Fragment key={i}><dt>{str(f.title)}</dt><dd><Markdown text={str(f.value)} /></dd></Fragment>)}</dl>;
    case "ActionSet":
      return <InlineActions actions={list<Action>(e.actions)} visible={visible} toggle={toggle} form={form} />;
    default:
      return null;
  }
}

function InlineActions({ actions, visible, toggle, form }: { actions: Action[] } & Ctx) {
  const [shown, setShown] = useState<number | null>(null);
  return <>
    <Actions actions={actions} shown={shown} setShown={setShown} toggle={toggle} form={form} />
    {shown !== null && actions[shown]?.type === "Action.ShowCard" && <div className="bc-card-shown">
      <CardBody card={actions[shown].card as Json} visible={visible} toggle={toggle} form={form} /></div>}
  </>;
}

/** One input of a bot's card, labelled; a required one left empty says so when an action is used. */
function InputView({ e, form }: { e: Element; form: Form }) {
  const { t } = useTranslation();
  const domId = useId();
  const id = str(e.id);
  const value = form.values[id] ?? initialValue(e);
  const set = (v: string) => form.setValue(id, v);
  const label = str(e.label) || str(e.placeholder) || str(e.title) || id;
  const invalid = form.missing.includes(id);
  const common = { id: domId, "aria-invalid": invalid || undefined, "aria-required": e.isRequired === true || undefined };
  let field: ReactNode;
  switch (e.type) {
    case "Input.Toggle": {
      const on = str(e.valueOn) || "true"; const off = str(e.valueOff) || "false";
      return <div className="bc-card-input"><label><input type="checkbox" {...common} checked={value === on} onChange={(ev) => set(ev.target.checked ? on : off)} />
        {" "}{str(e.title)}</label>{invalid && <span className="bc-card-error">{str(e.errorMessage) || t("chat.cardAction.required")}</span>}</div>;
    }
    case "Input.ChoiceSet": {
      const choices = list<Json>(e.choices);
      const multi = e.isMultiSelect === true;
      const chosen = value ? value.split(",") : [];
      if (e.style === "expanded" || multi) {
        return <fieldset className="bc-card-input" aria-invalid={invalid || undefined}><legend>{label}</legend>
          {choices.map((c) => <label key={str(c.value)}><input type={multi ? "checkbox" : "radio"} name={domId} checked={chosen.includes(str(c.value))}
            onChange={(ev) => set(multi ? (ev.target.checked ? [...chosen, str(c.value)] : chosen.filter((v) => v !== str(c.value))).join(",") : str(c.value))} />
            {" "}{str(c.title)}</label>)}
          {invalid && <span className="bc-card-error">{str(e.errorMessage) || t("chat.cardAction.required")}</span>}</fieldset>;
      }
      field = <select {...common} value={value} onChange={(ev) => set(ev.target.value)}>
        <option value="">{str(e.placeholder)}</option>
        {choices.map((c) => <option key={str(c.value)} value={str(c.value)}>{str(c.title)}</option>)}</select>;
      break;
    }
    case "Input.Number":
      field = <input type="number" {...common} value={value} placeholder={str(e.placeholder)} min={typeof e.min === "number" ? e.min : undefined}
        max={typeof e.max === "number" ? e.max : undefined} onChange={(ev) => set(ev.target.value)} />;
      break;
    case "Input.Date":
      field = <input type="date" {...common} value={value} onChange={(ev) => set(ev.target.value)} />;
      break;
    default:
      field = e.isMultiline === true
        ? <textarea {...common} value={value} placeholder={str(e.placeholder)} maxLength={typeof e.maxLength === "number" ? e.maxLength : undefined} onChange={(ev) => set(ev.target.value)} />
        : <input type="text" {...common} value={value} placeholder={str(e.placeholder)} maxLength={typeof e.maxLength === "number" ? e.maxLength : undefined}
          onChange={(ev) => set(ev.target.value)} />;
  }
  return <div className="bc-card-input"><label htmlFor={domId}>{label}</label>{field}
    {invalid && <span className="bc-card-error">{str(e.errorMessage) || t("chat.cardAction.required")}</span>}</div>;
}

function Actions({ actions, shown, setShown, toggle, form }: { actions: Action[]; shown: number | null; setShown: (i: number | null) => void;
  toggle: (targets: unknown[]) => void; form: Form }) {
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
    if (a.type === "Action.Execute" || a.type === "Action.Submit") {
      return <button key={i} type="button" className="bc-card-action" disabled={!form.submit} onClick={() => form.submit?.(a)}>{str(a.title)}</button>;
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
