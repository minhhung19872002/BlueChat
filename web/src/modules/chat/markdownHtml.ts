/**
 * Markdown to message HTML (T-852), for writing in Markdown: what the composer sends and "Preview message" shows. The HTML stays inside
 * what the server keeps (MessageContent: h1–h3, lists, quotes, code blocks with a language, tables, links, rules, bold/italic/strike).
 * Everything typed is escaped first, so only these structures become markup.
 */
const escape = (text: string) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

export function inlineMarkdown(source: string): string {
  const codes: string[] = [];
  let text = escape(source).replace(/`([^`]+)`/g, (_, code: string) => `\u0000${codes.push(code) - 1}\u0000`);
  text = text
    // A picture elsewhere is a link: showing it would tell that site who reads this.
    .replace(/!(?=\[[^\]]+\]\(https?:)/g, "")
    .replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, (_, label: string, url: string) => `<a href="${url}">${label}</a>`)
    .replace(/\*\*(.+?)\*\*|__(.+?)__/g, (_, a?: string, b?: string) => `<strong>${a ?? b}</strong>`)
    .replace(/(^|[^\w*])\*(?!\s)(.+?)\*(?!\w)/g, "$1<em>$2</em>")
    .replace(/(^|[^\w])_(?!\s)(.+?)_(?!\w)/g, "$1<em>$2</em>")
    .replace(/~~(.+?)~~/g, "<s>$1</s>");
  return text.replace(/\u0000(\d+)\u0000/g, (_, index: string) => `<code>${codes[Number(index)]}</code>`);
}

const cells = (line: string) => line.trim().replace(/^\||\|$/g, "").split("|").map((cell) => cell.trim());

const ITEM = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/;
const indent = (space: string) => space.replace(/\t/g, "    ").length;

/** The list starting at `from`, lists inside its items too (indented under them), and the first line after it. */
function listAt(lines: string[], from: number): [html: string, next: number] {
  const first = ITEM.exec(lines[from]!)!;
  const level = indent(first[1]!);
  const ordered = /\d/.test(first[2]!);
  const items: string[] = [];
  let i = from;
  while (i < lines.length) {
    const item = ITEM.exec(lines[i]!);
    if (!item) break;
    const depth = indent(item[1]!);
    if (depth >= level + 2 && items.length > 0) {
      const [inner, next] = listAt(lines, i);
      items[items.length - 1] += inner;
      i = next;
      continue;
    }
    if (depth < level - 1 || /\d/.test(item[2]!) !== ordered) break;
    const task = /^\[([ xX])\]\s+(.*)$/.exec(item[3]!);
    items.push(task ? `${task[1] === " " ? "☐" : "☑"} ${inlineMarkdown(task[2]!)}` : inlineMarkdown(item[3]!));
    i++;
  }
  const tag = ordered ? "ol" : "ul";
  return [`<${tag}>${items.map((item) => `<li>${item}</li>`).join("")}</${tag}>`, i];
}

/** `document`: a Markdown file, where a line end inside a paragraph is a space; in a message it is a line of its own. */
export function markdownToHtml(source: string, document = false): string {
  const lines = source.replace(/\r\n?/g, "\n").split("\n");
  const out: string[] = [];
  let paragraph: string[] = [];
  const flush = () => { if (paragraph.length) { out.push(`<p>${paragraph.map(inlineMarkdown).join(document ? " " : "<br>")}</p>`); paragraph = []; } };
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i]!;
    const fence = /^\s*```\s*([A-Za-z0-9+#-]{0,30})\s*$/.exec(line);
    if (fence) {
      flush();
      const body: string[] = [];
      for (i++; i < lines.length && !/^\s*```\s*$/.test(lines[i]!); i++) body.push(lines[i]!);
      const language = fence[1] ? ` class="language-${fence[1].toLowerCase()}"` : "";
      out.push(`<pre><code${language}>${escape(body.join("\n"))}</code></pre>`);
      continue;
    }
    if (!line.trim()) { flush(); continue; }
    const heading = /^(#{1,6})\s+(.*)$/.exec(line);
    if (heading) { flush(); const level = Math.min(heading[1]!.length, 3); out.push(`<h${level}>${inlineMarkdown(heading[2]!)}</h${level}>`); continue; }
    if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) { flush(); out.push("<hr>"); continue; }
    if (/^\s*>/.test(line)) {
      flush();
      const quoted: string[] = [];
      for (; i < lines.length && /^\s*>/.test(lines[i]!); i++) quoted.push(lines[i]!.replace(/^\s*>\s?/, ""));
      i--;
      out.push(`<blockquote>${markdownToHtml(quoted.join("\n"), document)}</blockquote>`);
      continue;
    }
    if (ITEM.test(line)) {
      flush();
      const [html, next] = listAt(lines, i);
      out.push(html);
      i = next - 1;
      continue;
    }
    if (line.includes("|") && /^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$/.test(lines[i + 1] ?? "")) {
      flush();
      const head = cells(line);
      const rows: string[][] = [];
      for (i += 2; i < lines.length && lines[i]!.includes("|") && lines[i]!.trim(); i++) rows.push(cells(lines[i]!));
      i--;
      out.push(`<table><thead><tr>${head.map((cell) => `<th>${inlineMarkdown(cell)}</th>`).join("")}</tr></thead><tbody>${
        rows.map((row) => `<tr>${head.map((_, c) => `<td>${inlineMarkdown(row[c] ?? "")}</td>`).join("")}</tr>`).join("")}</tbody></table>`);
      continue;
    }
    paragraph.push(line);
  }
  flush();
  return out.join("");
}
