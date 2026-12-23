import { forwardRef, useImperativeHandle, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { markdownToHtml } from "./markdownHtml";
import type { RichEditorHandle } from "./RichEditor";

export const COMPOSE_MODE_KEY = "bc.composeMode";
/** "Teams will remember the user's selected compose mode and apply it across chats and channels until the user switches modes." */
export function readComposeMode(): "rich" | "markdown" {
  try { return localStorage.getItem(COMPOSE_MODE_KEY) === "markdown" ? "markdown" : "rich"; } catch { return "rich"; }
}
export function writeComposeMode(mode: "rich" | "markdown"): void {
  try { if (mode === "markdown") localStorage.setItem(COMPOSE_MODE_KEY, "markdown"); else localStorage.removeItem(COMPOSE_MODE_KEY); } catch { /* private mode */ }
}

type Tool = { key: string; wrap?: [string, string]; line?: string; block?: string };
const TOOLS: Tool[] = [
  { key: "bold", wrap: ["**", "**"] }, { key: "italic", wrap: ["_", "_"] }, { key: "strike", wrap: ["~~", "~~"] },
  { key: "heading", line: "## " }, { key: "bullets", line: "- " }, { key: "numbers", line: "1. " }, { key: "quote", line: "> " },
  { key: "code", wrap: ["`", "`"] }, { key: "codeBlock", wrap: ["```\n", "\n```"] }, { key: "link", wrap: ["[", "](https://)"] },
  { key: "table", block: "| Column | Column |\n| --- | --- |\n|  |  |\n" },
];

/**
 * Writing in Markdown (T-852; Microsoft Teams Message Center MC1562278: "Users can write and edit with Markdown syntax intact, without
 * formatting automatically rendering as they type."; "A dedicated Markdown toolbar" to "insert formatting syntax"; "turn on Preview
 * message to see the rendered formatting before sending"). Enter starts a new line; Ctrl+Enter sends. The message goes out formatted.
 */
export const MarkdownEditor = forwardRef<RichEditorHandle, {
  label: string; placeholder?: string; initialText: string; disabled?: boolean; autoFocus?: boolean;
  onChange: (html: string, text: string) => void;
}>(function MarkdownEditor({ label, placeholder, initialText, disabled, autoFocus, onChange }, ref) {
  const { t } = useTranslation();
  const [source, setSource] = useState(initialText);
  const [preview, setPreview] = useState(false);
  const box = useRef<HTMLTextAreaElement>(null);
  const now = useRef(source);
  now.current = source;
  const html = useMemo(() => markdownToHtml(source), [source]);
  const change = (value: string) => {
    setSource(value);
    const rendered = markdownToHtml(value);
    const template = document.createElement("template");
    template.innerHTML = rendered;
    onChange(value.trim() ? rendered : "", value.trim() ? (template.content.textContent || value).trim() : "");
  };
  const insert = (before: string, after = "") => {
    const area = box.current;
    const start = area?.selectionStart ?? source.length;
    const end = area?.selectionEnd ?? source.length;
    const next = source.slice(0, start) + before + source.slice(start, end) + after + source.slice(end);
    change(next);
    requestAnimationFrame(() => { area?.focus(); area?.setSelectionRange(start + before.length, end + before.length); });
  };
  const apply = (tool: Tool) => {
    if (tool.wrap) return insert(tool.wrap[0], tool.wrap[1]);
    if (tool.block) return insert(source && !source.endsWith("\n") ? `\n${tool.block}` : tool.block);
    const area = box.current;
    const start = area?.selectionStart ?? source.length;
    const lineStart = source.lastIndexOf("\n", start - 1) + 1;
    change(source.slice(0, lineStart) + tool.line + source.slice(lineStart));
  };
  useImperativeHandle(ref, () => ({
    insertText: (text) => insert(text),
    insertCustomEmoji: (_key, name) => insert(`:${name}:`),
    clear: () => { setSource(""); setPreview(false); },
    take: () => {
      const kept = source;
      change("");
      setPreview(false);
      return () => change(now.current ? `${kept}\n${now.current}` : kept);
    },
    focus: () => box.current?.focus(),
    codeBlock: () => insert("```\n", "\n```"),
  }));
  return <div className="bc-markdown-editor">
    <div className="bc-markdown-toolbar" role="toolbar" aria-label={t("composer.markdown.toolbar")}>
      {TOOLS.map((tool) => <button key={tool.key} type="button" disabled={disabled || preview} onClick={() => apply(tool)}>{t(`composer.markdown.${tool.key}`)}</button>)}
      <label className="bc-markdown-preview-toggle"><input type="checkbox" checked={preview} onChange={(event) => setPreview(event.target.checked)} /> {t("composer.markdown.preview")}</label>
    </div>
    {preview
      ? <div className="bc-markdown-preview bc-message-body" role="region" aria-label={t("composer.markdown.preview")} dangerouslySetInnerHTML={{ __html: html }} />
      : <textarea ref={box} autoFocus={autoFocus} aria-label={label} placeholder={placeholder} value={source} disabled={disabled} rows={3}
        onChange={(event) => change(event.target.value)} />}
  </div>;
});
