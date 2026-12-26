/**
 * The name of an icon button for those who see it (T-994): `<button {...named(t("chat.reply"), "R")}><Icon aria-hidden /></button>`.
 * The name is written once, as `aria-label`; the tip shows that same text and is hidden from screen readers, which so say it once.
 * `startIconTips` runs once per document and serves every such button in it: on hover with a mouse or pen, and on keyboard focus.
 */
export function named(name: string, keys?: string): { "aria-label": string; "data-tip": string; "aria-keyshortcuts"?: string } {
  const shown = keys && (keys.length === 1 ? keys.toUpperCase() : keys);
  return {
    "aria-label": name,
    "data-tip": shown ?? "",
    // A key alone works on the message, which says so itself, not on its buttons.
    ...(shown?.includes("+") ? { "aria-keyshortcuts": shown.replace("Ctrl", "Control").replace("⌘", "Meta") } : {}),
  };
}

/** The Ctrl key as this computer calls it. */
export const modifierKey = typeof navigator !== "undefined" && /Mac/.test(navigator.platform) ? "⌘" : "Ctrl";

/** A pointer passing over a row of buttons shows nothing; once a tip is up, the next one comes at once. */
export const TIP_DELAY_MS = 400;
const LEAVE_MS = 120;
const GAP = 6;

export function startIconTips(doc: Document = document): () => void {
  const view = doc.defaultView ?? window;
  const tip = doc.createElement("div");
  tip.className = "bc-icon-tip";
  tip.setAttribute("aria-hidden", "true");
  tip.setAttribute("popover", "manual"); // above dialogs and full-screen content
  let shown: HTMLElement | null = null;
  let waiting: HTMLElement | null = null;
  let timer = 0;
  let watch = 0;

  const hide = () => {
    view.clearTimeout(timer);
    view.clearInterval(watch);
    shown = waiting = null;
    tip.remove();
  };
  const show = (target: HTMLElement) => {
    hide();
    const name = target.getAttribute("aria-label");
    // An open menu under the button says what it is.
    if (!name || !target.isConnected || target.getAttribute("aria-expanded") === "true") return;
    const keys = target.dataset.tip;
    tip.replaceChildren(name);
    if (keys) tip.append(Object.assign(doc.createElement("kbd"), { textContent: keys }));
    doc.body.append(tip);
    tip.showPopover?.();
    const at = target.getBoundingClientRect();
    const size = tip.getBoundingClientRect();
    const left = Math.min(Math.max(at.left + at.width / 2 - size.width / 2, 4), Math.max(4, doc.documentElement.clientWidth - size.width - 4));
    const top = at.top - size.height - GAP >= 4 ? at.top - size.height - GAP : at.bottom + GAP;
    tip.style.left = `${left}px`;
    tip.style.top = `${top}px`;
    shown = target;
    // The button may go away under the tip: a message deleted elsewhere, its buttons hidden.
    watch = view.setInterval(() => { if (!target.isConnected || target.getClientRects().length === 0) hide(); }, 250);
  };
  const button = (event: Event) => (event.target instanceof view.Element ? event.target.closest<HTMLElement>("[data-tip]") : null);

  const onOver = (event: PointerEvent) => {
    if (event.pointerType === "touch") return;
    if (event.target instanceof view.Node && tip.contains(event.target)) { view.clearTimeout(timer); return; } // the tip itself may be read with the pointer on it
    const target = button(event);
    if (target && target === shown) { view.clearTimeout(timer); return; }
    if (target && target === waiting) return;
    view.clearTimeout(timer);
    waiting = target;
    if (target) timer = view.setTimeout(() => show(target), shown ? 0 : TIP_DELAY_MS);
    else if (shown && !shown.matches(":focus-visible")) timer = view.setTimeout(hide, LEAVE_MS);
  };
  const onLeave = (event: PointerEvent) => { if (!event.relatedTarget && event.pointerType !== "touch") hide(); };
  const onFocus = (event: FocusEvent) => {
    const target = button(event);
    if (target?.matches(":focus-visible")) show(target);
    else hide();
  };
  const onBlur = (event: FocusEvent) => { if (button(event) === shown) hide(); };
  const onKey = (event: KeyboardEvent) => { if (event.key === "Escape") hide(); };

  const events: [EventTarget, string, EventListener][] = [
    [doc, "pointerover", onOver as EventListener], [doc, "pointerout", onLeave as EventListener], [doc, "focusin", onFocus as EventListener],
    [doc, "focusout", onBlur as EventListener], [doc, "keydown", onKey as EventListener], [doc, "click", hide], [doc, "scroll", hide], [view, "blur", hide],
  ];
  for (const [on, name, handler] of events) on.addEventListener(name, handler, true);
  return () => {
    hide();
    for (const [on, name, handler] of events) on.removeEventListener(name, handler, true);
  };
}
