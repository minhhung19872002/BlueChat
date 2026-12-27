import DOMPurify from "dompurify";
import hljs from "highlight.js/lib/common";
import { useEffect, useMemo, useRef } from "react";
import { useTranslation } from "react-i18next";
import { customEmojiImage } from "../../api/customEmojis";
import { stickerImage } from "../../api/stickers";
import { usePersonCardOpener } from "../../presence/PersonCard";
import "./RichEditor.css";

const ALLOWED_TAGS = ["p", "br", "strong", "b", "em", "i", "u", "s", "strike", "del", "span", "h1", "h2", "h3", "ul", "ol", "li",
  "blockquote", "pre", "code", "a", "table", "thead", "tbody", "tr", "th", "td", "hr"];
const ALLOWED_ATTR = ["href", "class", "style", "data-type", "data-id", "colspan", "rowspan", "start", "target", "rel"];
// With ALLOWED_URI_REGEXP set, DOMPurify checks every attribute that is not "URI safe" against it, so target="_blank" or
// colspan="2" would be dropped; these carry no address (href is checked below).
const PURIFY = { ALLOWED_TAGS, ALLOWED_ATTR, ALLOWED_URI_REGEXP: /^(?:https?:|mailto:)/i, ADD_URI_SAFE_ATTR: ["target", "rel", "colspan", "rowspan", "start"] };

/** The same rules as the server (MessageContent): four CSS properties, each with the values the editor produces. */
const COLOUR = /^(?:[a-z]{3,20}|#[0-9a-f]{3,8}|rgba?\(\s*\d{1,3}\s*,\s*\d{1,3}\s*,\s*\d{1,3}\s*(?:,\s*(?:0|1|0?\.\d+)\s*)?\))$/i;
const CSS_RULES: Record<string, RegExp> = {
  "color": COLOUR,
  "background-color": COLOUR,
  // The editor's small and large sizes; anything else (9999px, 100vw) could cover the whole thread.
  "font-size": /^(?:12px|20px)$/,
  "text-align": /^(?:left|right|center|justify|start|end)$/,
};
const LANGUAGE_CLASS = /^language-[a-z0-9+#-]{1,30}$/;
/** Absolute web or mail links only, as on the server. */
const ABSOLUTE_LINK = /^(?:https?:\/\/\S|mailto:\S)/i;
/** A mention points at a person (GUID), at everyone in the chat, or in a channel post at the team, the channel or a tag. */
const MENTION_ID = /^(?:everyone|team|channel|(?:tag:)?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i;
const PERSON_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
/** An organisation emoji (T-062), as the server keeps it. */
const EMOJI_ID = /^custom:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
/** An organisation sticker (docs/00 D82), as the server keeps it. */
const STICKER_ID = /^sticker:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** Second line of defence (spec §1: DOMPurify in the browser) for HTML the server already sanitised, held to the server's
 * own rules so an older stored message gets the same treatment, plus syntax colouring of code blocks. */
export function sanitizeMessageHtml(html: string, checklist = false): string {
  const template = document.createElement("template");
  template.innerHTML = DOMPurify.sanitize(html, PURIFY);
  for (const element of template.content.querySelectorAll<HTMLElement>("*")) {
    // A language class on code blocks only.
    const language = element.localName === "code" ? [...element.classList].find((name) => LANGUAGE_CLASS.test(name)) : undefined;
    element.removeAttribute("class");
    if (language) element.className = language;
    // Link targets on links only, always opening a new tab without access back to BlueChat.
    const href = element.getAttribute("href");
    if (href !== null && (element.localName !== "a" || !ABSOLUTE_LINK.test(href.trim()))) element.removeAttribute("href");
    if (element.localName === "a") {
      element.setAttribute("target", "_blank");
      element.setAttribute("rel", "noopener noreferrer nofollow");
    } else {
      element.removeAttribute("target");
      element.removeAttribute("rel");
    }
    // A note's checklists (T-982); a message has none.
    const task = checklist && ((element.localName === "ul" && element.getAttribute("data-type") === "taskList")
      || (element.localName === "li" && element.getAttribute("data-type") === "taskItem" && PERSON_ID.test(element.getAttribute("data-id") ?? "")));
    if (!task || element.localName !== "li") element.removeAttribute("data-checked");
    // Mention markers on spans only.
    const mention = element.localName === "span" && element.getAttribute("data-type") === "mention" && MENTION_ID.test(element.getAttribute("data-id") ?? "");
    const emoji = element.localName === "span" && element.getAttribute("data-type") === "emoji" && EMOJI_ID.test(element.getAttribute("data-id") ?? "");
    const sticker = element.localName === "span" && element.getAttribute("data-type") === "sticker" && STICKER_ID.test(element.getAttribute("data-id") ?? "");
    // A shared contact (T-750): a person's id, never "everyone".
    const contact = element.localName === "span" && element.getAttribute("data-type") === "contact" && PERSON_ID.test(element.getAttribute("data-id") ?? "");
    if (!mention && !emoji && !sticker && !contact && !task) { element.removeAttribute("data-id"); element.removeAttribute("data-type"); }
    // DOMPurify keeps style as it is; keep only the allowed properties with their allowed values.
    const style = element.getAttribute("style");
    if (style !== null) {
      const kept = style.split(";").map((declaration) => declaration.split(":")).filter((parts) => parts.length === 2)
        .map(([name, value]) => [name!.trim().toLowerCase(), value!.trim()] as const)
        .filter(([name, value]) => CSS_RULES[name]?.test(value) ?? false);
      if (kept.length) element.setAttribute("style", kept.map(([name, value]) => `${name}: ${value}`).join("; "));
      else element.removeAttribute("style");
    }
  }

  template.content.querySelectorAll<HTMLElement>("code[class^='language-']").forEach((code) => {
    const language = code.className.slice("language-".length);
    if (hljs.getLanguage(language)) code.innerHTML = hljs.highlight(code.textContent ?? "", { language, ignoreIllegals: true }).value;
  });
  // highlight.js output is escaped text in spans with hljs classes; purify once more so nothing else can slip in.
  return DOMPurify.sanitize(template.innerHTML, PURIFY);
}

/** A bare address longer than this shows shortened (T-691). */
export const LONG_LINK = 60;

/** "https://example.com/a/very/long/path?with=query" as its start, an ellipsis and its end; the address itself is kept whole. */
export function shortLink(address: string): string {
  return address.length <= LONG_LINK ? address : `${address.slice(0, 40)}…${address.slice(-15)}`;
}

/** Copies part of a note with a checklist (T-982) so that the tick is seen wherever it is pasted: left to the browser, the checkbox would be
 * lost and its mark stay hidden. Text without a checklist item is the browser's to copy. */
function copyChecklist(event: React.ClipboardEvent) {
  const selection = window.getSelection();
  if (!selection || selection.isCollapsed || selection.rangeCount === 0) return;
  const range = selection.getRangeAt(0);
  const copied = document.createElement("div");
  const around = range.commonAncestorContainer;
  const into = around instanceof HTMLUListElement ? copied.appendChild(around.cloneNode(false)) : copied;
  into.appendChild(range.cloneContents());
  if (!copied.querySelector(".bc-task-mark")) return;
  copied.querySelectorAll(".bc-task-box").forEach((check) => check.remove());
  event.clipboardData.setData("text/html", copied.innerHTML);
  event.clipboardData.setData("text/plain", selection.toString());
  event.preventDefault();
}

/** A note's checklist as it is read (T-982): `onTick` is left out for people who may only read; it answers whether the tick was kept. */
export interface Checklist { onTick?: (itemId: string, checked: boolean) => Promise<boolean> }

export function SafeHtml({ html, className, checklist }: { html: string; className?: string; checklist?: Checklist }) {
  const { t } = useTranslation();
  const clean = useMemo(() => sanitizeMessageHtml(html, checklist !== undefined), [html, checklist !== undefined]);
  const box = useRef<HTMLDivElement>(null);
  // A person mentioned opens their profile card (T-344), by click or Enter, where the page provides cards.
  const openPerson = usePersonCardOpener();
  const personMention = (target: EventTarget | null) => {
    // A shared contact opens the same card (T-750: "Select the shared name to open the contact's profile").
    const span = target instanceof Element ? target.closest<HTMLElement>("span[data-type='mention'], span[data-type='contact']") : null;
    const id = span?.getAttribute("data-id") ?? "";
    return span && PERSON_ID.test(id) ? { id, name: (span.textContent ?? "").replace(/^@/, "") } : null;
  };
  useEffect(() => {
    for (const span of box.current?.querySelectorAll<HTMLElement>("span[data-type='mention'], span[data-type='contact']") ?? []) {
      if (!openPerson || !PERSON_ID.test(span.getAttribute("data-id") ?? "")) continue;
      span.setAttribute("role", "button");
      span.tabIndex = 0;
    }
  }, [clean, openPerson]);
  // Checkboxes of a note's checklist (T-982). In each a mark only a copy sees, so copied text keeps what is done.
  const tick = useRef(checklist?.onTick);
  tick.current = checklist?.onTick;
  const ticked = useRef<string | null>(null);
  const canTick = checklist?.onTick !== undefined;
  useEffect(() => {
    for (const item of box.current?.querySelectorAll<HTMLElement>("li[data-type='taskItem']") ?? []) {
      item.querySelectorAll(":scope > .bc-task-box, :scope > .bc-task-mark, :scope > p:first-of-type > .bc-task-mark").forEach((old) => old.remove());
      const id = item.getAttribute("data-id") ?? "";
      const done = item.getAttribute("data-checked") === "true";
      const check = document.createElement("input");
      check.type = "checkbox";
      check.className = "bc-task-box";
      check.checked = done;
      check.disabled = !canTick;
      const text = [...item.children].filter((child) => child.localName !== "ul" && child.localName !== "ol").map((child) => child.textContent).join(" ").trim();
      check.setAttribute("aria-label", t("notes.item", { text }));
      check.addEventListener("change", () => {
        ticked.current = id;
        void tick.current?.(id, check.checked).then((kept) => { if (!kept) check.checked = !check.checked; });
      });
      const mark = document.createElement("span");
      mark.className = "bc-task-mark";
      mark.setAttribute("aria-hidden", "true");
      mark.textContent = done ? "\u2611 " : "\u2610 ";
      (item.querySelector(":scope > p") ?? item).prepend(mark);
      item.prepend(check);
      // The page is drawn anew after a tick: the keyboard stays on the item.
      if (ticked.current === id && (document.activeElement === null || document.activeElement === document.body)) {
        check.focus({ preventScroll: true });
        ticked.current = null;
      }
    }
  }, [clean, canTick, t]);
  // Long addresses (T-691; Microsoft Support "Send a file, picture, or link in Microsoft Teams", read 2026-12-15: "Teams may truncate long
  // URLs for readability"): a link whose text is its own long address shows shortened, the whole address on hover; it opens the same page.
  useEffect(() => {
    for (const link of box.current?.querySelectorAll<HTMLAnchorElement>("a[href]") ?? []) {
      const address = link.getAttribute("href") ?? "";
      if (link.childElementCount > 0 || link.textContent?.trim() !== address || address.length <= LONG_LINK) continue;
      link.textContent = shortLink(address);
      link.title = address;
    }
  }, [clean]);
  // Organisation emojis show their image (fetched with the session, as an object URL); the name stays for screen readers.
  useEffect(() => {
    // Code blocks of more than one line get line numbers (T-316; Microsoft Support "What's new in Microsoft Teams", May 2026, read
    // 2026-12-13: shared code is formatted "with line numbers"). The gutter is built here, not from the sender's HTML; it is hidden from
    // screen readers and is not selected, so copying the code copies only the code.
    for (const pre of box.current?.querySelectorAll<HTMLElement>("pre") ?? []) {
      const code = pre.querySelector("code");
      if (!code || pre.querySelector(".bc-code-lines")) continue;
      const lines = (code.textContent ?? "").replace(/\n$/, "").split("\n").length;
      if (lines < 2) continue;
      const gutter = document.createElement("span");
      gutter.className = "bc-code-lines";
      gutter.setAttribute("aria-hidden", "true");
      gutter.textContent = Array.from({ length: lines }, (_, index) => String(index + 1)).join("\n");
      pre.classList.add("has-line-numbers");
      pre.prepend(gutter);
    }
    // "Wrap text" (T-583; Microsoft Support "Use code blocks in Microsoft Teams", read 2026-12-15: More options inside the code block,
    // Display option, Wrap text): long lines wrap in this view of the block, for this reader only. Numbers are left out while wrapped, as a
    // wrapped line would no longer sit beside its number.
    for (const pre of box.current?.querySelectorAll<HTMLElement>("pre") ?? []) {
      if (!pre.querySelector("code") || pre.querySelector(".bc-code-wrap")) continue;
      const wrap = document.createElement("button");
      wrap.type = "button";
      wrap.className = "bc-code-wrap";
      wrap.textContent = t("chat.codeWrap");
      wrap.setAttribute("aria-pressed", "false");
      wrap.addEventListener("click", () => {
        const on = pre.classList.toggle("is-wrapped");
        wrap.setAttribute("aria-pressed", String(on));
      });
      pre.append(wrap);
    }
    const spans = [...(box.current?.querySelectorAll<HTMLElement>("span[data-type='emoji']") ?? [])];
    if (spans.length === 0 && !box.current?.querySelector("span[data-type='sticker']")) return;
    let live = true;
    for (const span of spans) {
      const key = span.getAttribute("data-id") ?? "";
      void customEmojiImage(key).then((url) => {
        if (!live || span.querySelector("img")) return;
        const img = document.createElement("img");
        img.src = url;
        img.alt = span.textContent ?? "";
        img.className = "bc-custom-emoji";
        span.setAttribute("aria-label", span.textContent ?? "");
        span.replaceChildren(img);
      }).catch(() => undefined);
    }
    const stickers = [...(box.current?.querySelectorAll<HTMLElement>("span[data-type='sticker']") ?? [])];
    for (const span of stickers) {
      void stickerImage(span.getAttribute("data-id") ?? "").then((url) => {
        if (!live || span.querySelector("img")) return;
        const img = document.createElement("img");
        img.src = url;
        img.alt = span.textContent ?? "";
        img.className = "bc-sticker";
        span.setAttribute("aria-label", span.textContent ?? "");
        span.replaceChildren(img);
      }).catch(() => undefined);
    }
    return () => { live = false; };
  }, [clean, t]);
  return <div ref={box} className={className} dangerouslySetInnerHTML={{ __html: clean }} onCopy={checklist ? copyChecklist : undefined}
    onClick={openPerson ? (event) => { const found = personMention(event.target); if (found) openPerson(found.id, found.name); } : undefined}
    onKeyDown={openPerson ? (event) => {
      const found = event.key === "Enter" ? personMention(event.target) : null;
      if (found) { event.preventDefault(); event.stopPropagation(); openPerson(found.id, found.name); }
    } : undefined} />;
}
