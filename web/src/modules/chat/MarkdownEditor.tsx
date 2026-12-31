import { forwardRef, useId, useImperativeHandle, useMemo, useRef, useState, useSyncExternalStore, type ClipboardEvent, type KeyboardEvent } from "react";
import { useTranslation } from "react-i18next";
import { htmlToMarkdown, mentionToken } from "./htmlMarkdown";
import { markdownToHtml } from "./markdownHtml";
import { pastedInternetImage, type MentionItem, type RichEditorHandle } from "./RichEditor";
import { useSession } from "../../store/session";
import "./MarkdownEditor.css";

export const COMPOSE_MODE_KEY = "bc.composeMode";
/** "Teams will remember the user's selected compose mode and apply it across chats and channels until the user switches modes." */
type ComposeMode = "rich" | "markdown";
const watchers = new Set<() => void>();
// What was chosen, where the browser keeps nothing.
let chosenHere: ComposeMode = "rich";
function readComposeMode(): ComposeMode {
  try { return localStorage.getItem(COMPOSE_MODE_KEY) === "markdown" ? "markdown" : "rich"; } catch { return chosenHere; }
}
function writeComposeMode(mode: ComposeMode): void {
  chosenHere = mode;
  try { if (mode === "markdown") localStorage.setItem(COMPOSE_MODE_KEY, "markdown"); else localStorage.removeItem(COMPOSE_MODE_KEY); } catch { /* private mode */ }
  watchers.forEach((changed) => changed());
}
const watch = (changed: () => void) => { watchers.add(changed); return () => { watchers.delete(changed); }; };
/** The compose mode, the same in every box on the page. */
export function useComposeMode(): [ComposeMode, (mode: ComposeMode) => void] {
  return [useSyncExternalStore(watch, readComposeMode), writeComposeMode];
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
 * "@" and a name offers the people who can be mentioned (T-1048); only a name chosen from the list mentions someone.
 */
export const MarkdownEditor = forwardRef<RichEditorHandle, {
  label: string; placeholder?: string; initialHtml: string; mentionItems?: MentionItem[]; disabled?: boolean; autoFocus?: boolean;
  onChange: (html: string, text: string) => void; onSubmit?: () => void; onFiles?: (files: File[]) => void;
}>(function MarkdownEditor({ label, placeholder, initialHtml, mentionItems = [], disabled, autoFocus, onChange, onSubmit, onFiles }, ref) {
  const { t } = useTranslation();
  const [initial] = useState(() => htmlToMarkdown(initialHtml));
  const mentions = useRef(initial.mentions);
  const [source, setSource] = useState(initial.source);
  const [caret, setCaret] = useState<number | null>(null);
  const [closedAt, setClosedAt] = useState<number | null>(null);
  const [selected, setSelected] = useState(0);
  const listId = useId();
  const [preview, setPreview] = useState(false);
  const box = useRef<HTMLTextAreaElement>(null);
  const now = useRef(source);
  now.current = source;
  const html = useMemo(() => markdownToHtml(source, false, mentions.current), [source]);
  const change = (value: string) => {
    setSource(value);
    const rendered = markdownToHtml(value.trimEnd(), false, mentions.current);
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
  // What is being typed after "@", up to the caret.
  const typed = caret === null || preview ? null : /(?:^|[\s([])@([^\n@]{0,60})$/.exec(source.slice(0, caret));
  const from = typed ? caret! - typed[1]!.length - 1 : -1;
  const people = typed && from !== closedAt ? mentionItems.filter((item) => item.label.toLocaleLowerCase().includes(typed[1]!.toLocaleLowerCase())).slice(0, 8) : [];
  const active = Math.min(selected, people.length - 1);
  const choose = (person: MentionItem) => {
    const token = mentionToken(mentions.current, person.id, person.label);
    mentions.current.set(token, { id: person.id, label: person.label });
    const after = source.slice(caret!);
    const next = `@${token}${/^\s/.test(after) ? "" : " "}`;
    change(source.slice(0, from) + next + after);
    const at = from + next.length;
    setCaret(at);
    setClosedAt(from);
    requestAnimationFrame(() => { box.current?.focus(); box.current?.setSelectionRange(at, at); });
  };
  const pasteInternet = useSession((state) => state.me?.pasteInternetImage) !== false;
  const [blocked, setBlocked] = useState(false);
  const onPaste = (event: ClipboardEvent) => {
    const files = Array.from(event.clipboardData.files);
    const refused = !pasteInternet && pastedInternetImage(files, event.clipboardData.getData("text/html"));
    setBlocked(refused);
    if (files.length === 0 || (!refused && !onFiles)) return;
    event.preventDefault();
    if (!refused) onFiles?.(files);
  };
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Enter" && (event.ctrlKey || event.metaKey) && onSubmit && !event.nativeEvent.isComposing) {
      event.preventDefault();
      onSubmit();
      return;
    }
    if (people.length === 0 || event.ctrlKey || event.metaKey || event.altKey || event.nativeEvent.isComposing) return;
    if (event.key === "ArrowDown") setSelected((active + 1) % people.length);
    else if (event.key === "ArrowUp") setSelected((active + people.length - 1) % people.length);
    else if (event.key === "Enter" || event.key === "Tab") choose(people[active]!);
    else if (event.key === "Escape") setClosedAt(from);
    else return;
    event.preventDefault();
    event.stopPropagation();
  };
  useImperativeHandle(ref, () => ({
    insertText: (text) => insert(text),
    insertCustomEmoji: (_key, name) => insert(`:${name}:`),
    clear: () => { mentions.current = new Map(); setSource(""); setPreview(false); setCaret(null); },
    take: () => {
      const [kept, chosen] = [source, mentions.current];
      mentions.current = new Map();
      change("");
      setPreview(false);
      setCaret(null);
      return () => {
        mentions.current = new Map([...mentions.current, ...chosen]);
        change(now.current ? `${kept}\n${now.current}` : kept);
      };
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
      : <div className="bc-markdown-box">
        {people.length > 0 && <ul id={listId} className="bc-mention-list" role="listbox" aria-label={t("composer.markdown.people")}>
          {people.map((person, index) => <li key={person.id} id={`${listId}-${index}`} role="option" aria-selected={index === active}
            onMouseDown={(event) => { event.preventDefault(); choose(person); }}>{person.label}</li>)}
        </ul>}
        <textarea ref={box} autoFocus={autoFocus} aria-label={label} placeholder={placeholder} value={source} disabled={disabled} rows={3}
          aria-autocomplete="list" aria-controls={people.length > 0 ? listId : undefined} aria-activedescendant={people.length > 0 ? `${listId}-${active}` : undefined}
          onKeyDown={onKeyDown} onPaste={onPaste} onBlur={() => setCaret(null)}
          onSelect={(event) => setCaret(event.currentTarget.selectionStart === event.currentTarget.selectionEnd ? event.currentTarget.selectionStart : null)}
          onChange={(event) => { change(event.target.value); setCaret(event.target.selectionStart); setSelected(0); if (closedAt !== null && event.target.value[closedAt] !== "@") setClosedAt(null); }} />
      </div>}
    {blocked && <p className="bc-composer-error" role="alert">{t("composer.internetImageBlocked")}</p>}
  </div>;
});
