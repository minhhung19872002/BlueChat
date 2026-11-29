import DOMPurify from "dompurify";
import hljs from "highlight.js/lib/common";
import { useMemo } from "react";

const ALLOWED_TAGS = ["p", "br", "strong", "b", "em", "i", "u", "s", "strike", "del", "span", "h1", "h2", "h3", "ul", "ol", "li",
  "blockquote", "pre", "code", "a", "table", "thead", "tbody", "tr", "th", "td", "hr"];
const ALLOWED_ATTR = ["href", "class", "style", "data-type", "data-id", "colspan", "rowspan", "start", "target", "rel"];
const PURIFY = { ALLOWED_TAGS, ALLOWED_ATTR, ALLOWED_URI_REGEXP: /^(?:https?:|mailto:)/i };

/** The same rules as the server (MessageContent): only these CSS properties, with plain values. */
const CSS_PROPERTIES = new Set(["color", "background-color", "font-size", "text-align"]);
const CSS_VALUE = /^[#\w\s.,%()-]{1,60}$/;
const LANGUAGE_CLASS = /^language-[a-z0-9+#-]{1,30}$/;
/** Absolute web or mail links only, as on the server. */
const ABSOLUTE_LINK = /^(?:https?:\/\/\S|mailto:\S)/i;
/** A mention points at a person (GUID) or at everyone in the chat. */
const MENTION_ID = /^(?:everyone|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i;

/** Second line of defence (spec §1: DOMPurify in the browser) for HTML the server already sanitised, held to the server's
 * own rules so an older stored message gets the same treatment, plus syntax colouring of code blocks. */
export function sanitizeMessageHtml(html: string): string {
  const template = document.createElement("template");
  template.innerHTML = DOMPurify.sanitize(html, PURIFY);
  for (const element of template.content.querySelectorAll<HTMLElement>("*")) {
    // A language class on code blocks only.
    const language = element.localName === "code" ? [...element.classList].find((name) => LANGUAGE_CLASS.test(name)) : undefined;
    element.removeAttribute("class");
    if (language) element.className = language;
    // Link targets on links only; mention markers on spans only.
    const href = element.getAttribute("href");
    if (href !== null && (element.localName !== "a" || !ABSOLUTE_LINK.test(href.trim()))) element.removeAttribute("href");
    const mention = element.localName === "span" && element.getAttribute("data-type") === "mention" && MENTION_ID.test(element.getAttribute("data-id") ?? "");
    if (!mention) { element.removeAttribute("data-id"); element.removeAttribute("data-type"); }
    // DOMPurify keeps style as it is; keep only the allowed properties with plain values (no url(), expression(), …).
    const style = element.getAttribute("style");
    if (style !== null) {
      const kept = style.split(";").map((declaration) => declaration.split(":")).filter((parts) => parts.length === 2)
        .map(([name, value]) => [name!.trim().toLowerCase(), value!.trim()] as const)
        .filter(([name, value]) => CSS_PROPERTIES.has(name) && CSS_VALUE.test(value) && !/url\(|expression\(|javascript|vbscript/i.test(value));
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

export function SafeHtml({ html, className }: { html: string; className?: string }) {
  const clean = useMemo(() => sanitizeMessageHtml(html), [html]);
  return <div className={className} dangerouslySetInnerHTML={{ __html: clean }} />;
}
