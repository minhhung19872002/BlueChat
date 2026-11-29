import DOMPurify from "dompurify";
import hljs from "highlight.js/lib/common";
import { useMemo } from "react";

const ALLOWED_TAGS = ["p", "br", "strong", "b", "em", "i", "u", "s", "strike", "del", "span", "h1", "h2", "h3", "ul", "ol", "li",
  "blockquote", "pre", "code", "a", "table", "thead", "tbody", "tr", "th", "td", "hr"];
const ALLOWED_ATTR = ["href", "class", "style", "data-type", "data-id", "colspan", "rowspan", "start", "target", "rel"];

/** Second line of defence (spec §1: DOMPurify in the browser) for HTML the server already sanitised, plus syntax
 * colouring of code blocks that carry a language class. */
export function sanitizeMessageHtml(html: string): string {
  const clean = DOMPurify.sanitize(html, { ALLOWED_TAGS, ALLOWED_ATTR, ALLOWED_URI_REGEXP: /^(?:https?:|mailto:)/i });
  const markersElsewhere = /<(?!span\b)[a-z0-9]+[^>]*\sdata-(?:id|type)=/i.test(clean);
  if (!clean.includes("language-") && !markersElsewhere) return clean;
  const template = document.createElement("template");
  template.innerHTML = clean;
  // Mention markers belong to spans only, as on the server.
  template.content.querySelectorAll<HTMLElement>("[data-id], [data-type]").forEach((element) => {
    if (element.localName !== "span") { element.removeAttribute("data-id"); element.removeAttribute("data-type"); }
  });
  template.content.querySelectorAll<HTMLElement>("code[class^='language-']").forEach((code) => {
    const language = code.className.slice("language-".length);
    if (hljs.getLanguage(language)) code.innerHTML = hljs.highlight(code.textContent ?? "", { language, ignoreIllegals: true }).value;
  });
  // highlight.js output is escaped text in spans; purify once more so nothing else can slip in.
  return DOMPurify.sanitize(template.innerHTML, { ALLOWED_TAGS, ALLOWED_ATTR, ALLOWED_URI_REGEXP: /^(?:https?:|mailto:)/i });
}

export function SafeHtml({ html, className }: { html: string; className?: string }) {
  const clean = useMemo(() => sanitizeMessageHtml(html), [html]);
  return <div className={className} dangerouslySetInnerHTML={{ __html: clean }} />;
}
