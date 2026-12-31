import type { MarkdownMention } from "./markdownHtml";

/** The name a person is written with after "@": their own, or with a number when someone else of that name is mentioned in the same text. */
export function mentionToken(mentions: ReadonlyMap<string, MarkdownMention>, id: string, label: string): string {
  for (let n = 1; ; n++) {
    const token = n === 1 ? label : `${label} (${n})`;
    const taken = mentions.get(token);
    if (!taken || taken.id === id) return token;
  }
}

/**
 * Message HTML to Markdown, the way back from markdownToHtml: a draft opened again, or text begun in the other compose mode, goes on as
 * Markdown with its lines, formatting and mentions (T-1048). What Markdown has no words for stays as its text.
 */
export function htmlToMarkdown(html: string): { source: string; mentions: Map<string, MarkdownMention> } {
  const mentions = new Map<string, MarkdownMention>();
  const template = document.createElement("template");
  template.innerHTML = html;

  const around = (mark: string, text: string) => {
    const [, before, words, after] = /^(\s*)([\s\S]*?)(\s*)$/.exec(text)!;
    return words ? `${before}${mark}${words}${mark}${after}` : text;
  };
  const inline = (node: Node): string => {
    if (node.nodeType === Node.TEXT_NODE) return node.textContent ?? "";
    if (!(node instanceof Element)) return "";
    const inner = () => [...node.childNodes].map(inline).join("");
    switch (node.tagName) {
      case "BR": return "\n";
      case "STRONG": case "B": return around("**", inner());
      case "EM": case "I": return around("_", inner());
      case "S": case "DEL": case "STRIKE": return around("~~", inner());
      case "CODE": return around("`", node.textContent ?? "");
      case "A": {
        const href = node.getAttribute("href") ?? "";
        return /^https?:\/\/[^\s)]+$/.test(href) && inner() !== href ? `[${inner()}](${href})` : inner();
      }
      case "SPAN": {
        const id = node.getAttribute("data-id");
        if (node.getAttribute("data-type") !== "mention" || !id) return inner();
        const label = node.getAttribute("data-label") ?? (node.textContent ?? "").trim().replace(/^@/, "");
        const token = mentionToken(mentions, id, label);
        mentions.set(token, { id, label });
        return `@${token}`;
      }
      default: return inner();
    }
  };
  const list = (node: Element, level: number): string => [...node.children].filter((item) => item.tagName === "LI").map((item, index) => {
    const nested = [...item.children].filter((child) => child.tagName === "UL" || child.tagName === "OL");
    const words = [...item.childNodes].filter((child) => !nested.includes(child as Element)).map(inline).join("").trim().replace(/\n+/g, " ");
    return [`${"    ".repeat(level)}${node.tagName === "OL" ? `${index + 1}.` : "-"} ${words}`, ...nested.map((child) => list(child, level + 1))].join("\n");
  }).join("\n");
  const blocks = (parent: ParentNode): string => {
    const out: string[] = [];
    let loose = "";
    const flush = () => { if (loose.trim()) out.push(loose.trim()); loose = ""; };
    for (const node of parent.childNodes) {
      const tag = node instanceof Element ? node.tagName : "";
      const block = (text: string) => { flush(); if (text) out.push(text); };
      const element = node as Element;
      if (tag === "P" || tag === "DIV") block(inline(node).trimEnd());
      else if (/^H[1-6]$/.test(tag)) block(`${"#".repeat(Number(tag[1]))} ${inline(node).replace(/\n/g, " ")}`);
      else if (tag === "UL" || tag === "OL") block(list(element, 0));
      else if (tag === "BLOCKQUOTE") block(blocks(element).split("\n").map((line) => (line ? `> ${line}` : ">")).join("\n"));
      else if (tag === "PRE") block(`\`\`\`${/language-([\w+#-]+)/.exec(element.querySelector("code")?.className ?? "")?.[1] ?? ""}\n${(node.textContent ?? "").replace(/\n$/, "")}\n\`\`\``);
      else if (tag === "HR") block("---");
      else if (tag === "TABLE") {
        const rows = [...element.querySelectorAll("tr")].map((row) => `| ${[...row.children].map((cell) => inline(cell).trim().replace(/\n+/g, " ")).join(" | ")} |`);
        const width = element.querySelector("tr")?.children.length ?? 0;
        block([rows[0] ?? "", `|${" --- |".repeat(width)}`, ...rows.slice(1)].join("\n"));
      } else loose += inline(node);
    }
    flush();
    return out.join("\n\n");
  };
  return { source: blocks(template.content), mentions };
}
