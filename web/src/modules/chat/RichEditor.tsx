import { BoldOutlined, CheckSquareOutlined, CodeOutlined, FontColorsOutlined, ItalicOutlined, LinkOutlined, OrderedListOutlined, StrikethroughOutlined, TableOutlined, UnderlineOutlined, UnorderedListOutlined } from "@ant-design/icons";
import { useSession } from "../../store/session";
import CodeBlockLowlight from "@tiptap/extension-code-block-lowlight";
import Mention from "@tiptap/extension-mention";
import { Placeholder } from "@tiptap/extension-placeholder";
import { TableKit } from "@tiptap/extension-table";
import { TextStyleKit } from "@tiptap/extension-text-style";
import { EditorContent, useEditor } from "@tiptap/react";
import StarterKit from "@tiptap/starter-kit";
import { createDocument, Extension, getHTMLFromFragment, markInputRule, textblockTypeInputRule, type Editor } from "@tiptap/core";
import { PluginKey, TextSelection } from "@tiptap/pm/state";
import Suggestion, { type SuggestionKeyDownProps, type SuggestionProps } from "@tiptap/suggestion";
import { common, createLowlight } from "lowlight";
import { forwardRef, useEffect, useImperativeHandle, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import "./RichEditor.css";
import { CustomEmojiNode } from "./customEmojiNode";
import { ContactNode } from "./contactNode";
import { checklistExtensions, withoutTaskMarks } from "./checklist";
import { mergeInto, mergeNotes } from "./noteMerge";
import { searchEmoji, type EmojiSuggestion } from "./EmojiPicker";
import { customEmojiImage, loadCustomEmojis } from "../../api/customEmojis";
import { colourChannels, highlights, type HighlightName } from "../../theme/tokens";

const lowlight = createLowlight(common);

// "Code Block remembers the last language you used." (T-582; Microsoft Support "Use code blocks in Microsoft Teams", read 2026-12-15).
const CODE_LANGUAGE_KEY = "bc.codeLanguage";
export function lastCodeLanguage(): string | null {
  try { return window.localStorage.getItem(CODE_LANGUAGE_KEY) || null; } catch { return null; }
}
function codeAttributes(): { language: string } | undefined {
  const language = lastCodeLanguage();
  return language ? { language } : undefined;
}
function rememberCodeLanguage(language: string | null) {
  try {
    if (language) window.localStorage.setItem(CODE_LANGUAGE_KEY, language); else window.localStorage.removeItem(CODE_LANGUAGE_KEY);
  } catch { /* storage unavailable: nothing to remember */ }
}

/** A code block that starts in the last language chosen, also from ``` typed in the box (``` with a language name keeps that one). */
const RememberingCodeBlock = CodeBlockLowlight.extend({
  addInputRules() {
    return [/^```([a-z]+)?[\s\n]$/, /^~~~([a-z]+)?[\s\n]$/].map((find) =>
      textblockTypeInputRule({ find, type: this.type, getAttributes: (match) => ({ language: match[1] || lastCodeLanguage() }) }));
  },
});

/**
 * Teams' Markdown (T-582; Microsoft Support "Use Markdown formatting in Microsoft Teams", read 2026-12-15, "Available markdown actions in
 * Teams"): *bold text* is bold, _italic text_ italic and ~strikethrough~ struck through. Ahead of the editor's own rules, so a single
 * star is bold rather than italic; **bold**, __bold__ and ~~struck~~ still work.
 */
export const teamsMarkdown = Extension.create({
  name: "teamsMarkdown",
  priority: 1000,
  addInputRules() {
    return [
      markInputRule({ find: /(?:^|\s)(\*(?!\s+\*)((?:[^*]+))\*(?!\s+\*))$/, type: this.editor.schema.marks.bold! }),
      markInputRule({ find: /(?:^|\s)(~(?!\s+~)((?:[^~]+))~(?!\s+~))$/, type: this.editor.schema.marks.strike! }),
    ];
  },
});
/** The languages highlighting knows; the server keeps the class only when it is a plain language name. */
const CODE_LANGUAGES = lowlight.listLanguages().sort();

/** Asks for a link's address for the selected text: empty removes the link; only web and mail addresses are taken. */
function askLink(editor: Editor, prompt: string): void {
  const previous = editor.getAttributes("link").href as string | undefined;
  const href = window.prompt(prompt, previous ?? "https://");
  if (href === null) return;
  const chain = editor.chain().focus();
  if (href === "") chain.extendMarkRange("link").unsetLink().run();
  else if (/^(https?:|mailto:)/i.test(href)) chain.extendMarkRange("link").setLink({ href }).run();
}

/**
 * The message box's formatting keys from the "Compose" list (T-419; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read
 * 2026-12-14): strikethrough Ctrl+Alt+X, block quote Ctrl+Alt+4, inline code Ctrl+Shift+C, code block Ctrl+Shift+B or Ctrl+Alt+5,
 * paragraph style Ctrl+Alt+P and insert link Ctrl+K. Bold, italic, underline and headings 1-3 (Ctrl+Alt+1/2/3) are the editor's own.
 * Placed before the editor's own keys, so Ctrl+Shift+B is the code block here, not a quote.
 */
export function teamsFormatKeys(linkPrompt: () => string) {
  return Extension.create({
    name: "teamsFormatKeys",
    priority: 1000,
    addKeyboardShortcuts() {
      return {
        "Mod-Alt-x": () => this.editor.chain().focus().toggleStrike().run(),
        "Mod-Alt-4": () => this.editor.chain().focus().toggleBlockquote().run(),
        "Mod-Shift-c": () => this.editor.chain().focus().toggleCode().run(),
        "Mod-Shift-b": () => this.editor.chain().focus().toggleCodeBlock(codeAttributes()).run(),
        "Mod-Alt-5": () => this.editor.chain().focus().toggleCodeBlock(codeAttributes()).run(),
        // "Ctrl + Shift + Alt + B" (Microsoft Support "Use code blocks in Microsoft Teams", read 2026-12-15).
        // With Ctrl and Alt both held (AltGr on Windows) ProseMirror keeps the shifted key name, so "B" here, not "b".
        "Mod-Shift-Alt-B": () => this.editor.chain().focus().toggleCodeBlock(codeAttributes()).run(),
        "Mod-Alt-p": () => this.editor.chain().focus().setParagraph().run(),
        "Mod-k": () => { askLink(this.editor, linkPrompt()); return true; },
      };
    },
  });
}

/** A mention keeps the name it shows when a saved text is opened for editing: the server stores the name as the chip's text, not beside it,
 * and without it the box showed the person's id (BUG-296). */
export const MentionNode = Mention.extend({
  addAttributes() {
    const attributes = this.parent?.() as Record<string, object>;
    return {
      ...attributes,
      label: {
        ...attributes.label,
        parseHTML: (element: HTMLElement) => element.getAttribute("data-label") ?? ((element.textContent ?? "").trim().replace(/^@/, "") || null),
      },
    };
  },
});

export interface MentionItem { id: string; label: string }

/**
 * An image copied from a web page (T-643): the clipboard carries the picture as a file and the page's HTML with an &lt;img&gt; whose address
 * is on the internet. A screenshot or a file copied from the computer has no such HTML.
 */
export function pastedInternetImage(files: readonly File[], html: string): boolean {
  return files.some((file) => file.type.startsWith("image/")) && /<img\b[^>]*\bsrc\s*=\s*["']?https?:\/\//i.test(html);
}

export interface RichEditorHandle {
  insertText: (text: string) => void;
  /** An organisation emoji (T-062), by its key and name. */
  insertCustomEmoji: (key: string, name: string) => void;
  clear: () => void;
  /** Empties the box for a message on its way (BUG-170); what comes back puts it back in front of anything typed since. */
  take: () => () => void;
  focus: () => void;
  /** Turns the current paragraph into a code block (the /code command). */
  codeBlock: () => void;
  /** Shared contacts (T-750), each a link to the person's card that notifies no one. */
  insertContacts?: (people: MentionItem[]) => void;
  /** Puts in what someone else changed between two saved versions of the page being edited (T-1041); not part of this person's undo. False
   * while a letter is being composed (an input method): ask again then. */
  merge?: (before: string, after: string) => boolean;
  /** The same on a text outside the editor: it still works when the editor is gone. */
  merger?: () => (before: string, after: string, mine: string) => string;
}

interface RichEditorProps {
  label: string;
  placeholder?: string;
  initialHtml?: string;
  disabled?: boolean;
  autoFocus?: boolean;
  /** People who can be mentioned with @ (plus "everyone"). */
  mentionItems?: MentionItem[];
  /** "Share someone's contact info" first in the @ list (T-750); called when it is chosen. */
  onShareContact?: () => void;
  shareContactLabel?: string;
  /** A shared note (T-982): checklists, and toolbar buttons for them and for mentions. */
  checklist?: boolean;
  /** Show the formatting toolbar ("expanded compose box"). */
  showToolbar?: boolean;
  onChange: (html: string, text: string) => void;
  /** Ctrl/Cmd+Enter, and Enter too when {@link enterSends}. */
  onSubmit?: () => void;
  /** The normal (not expanded) compose box: Enter sends, Shift+Enter starts a new line (BUG-095, as Teams). */
  enterSends?: boolean;
  /** Files pasted or dropped into the editor; without it, files are ignored by the editor. */
  onFiles?: (files: File[]) => void;
}

/** TipTap editor (spec §1). Markdown-style shortcuts come from StarterKit's input rules and teamsMarkdown: *bold*, _italic_, ~struck~, # heading,
 * - list, 1. list, > quote, ``` code block. The server sanitises whatever this produces. */
export const RichEditor = forwardRef<RichEditorHandle, RichEditorProps>(function RichEditor(
  { label, placeholder, initialHtml = "", disabled = false, autoFocus = false, mentionItems = [], showToolbar = false, onChange, onSubmit, onFiles, enterSends = false,
    onShareContact, shareContactLabel, checklist = false }, ref) {
  const { t, i18n } = useTranslation();
  const items = useRef(mentionItems);
  items.current = mentionItems;
  const share = useRef<{ run?: () => void; label: string }>({ label: "" });
  share.current = { run: onShareContact, label: shareContactLabel ?? "" };
  const submit = useRef(onSubmit);
  submit.current = onSubmit;
  // "Enter starts a new line" in Settings (T-339) leaves sending to Ctrl/Cmd+Enter in every compose box.
  const newline = useSession((state) => state.settings?.enterKey) === "newline";
  const enter = useRef(enterSends && !newline);
  enter.current = enterSends && !newline;
  const files = useRef(onFiles);
  files.current = onFiles;
  const pasteInternet = useRef(true);
  pasteInternet.current = useSession((state) => state.me?.pasteInternetImage) !== false;
  const [blocked, setBlocked] = useState(false);
  const takeFiles = (list: FileList | null | undefined) => {
    const chosen = Array.from(list ?? []);
    if (chosen.length === 0 || !files.current) return false;
    files.current(chosen);
    return true;
  };

  // While the @ list is open, Ctrl+Enter belongs to it (pick a person), not to sending.
  const suggesting = useRef(false);
  const editor = useEditor({
    extensions: [
      StarterKit.configure({ codeBlock: false, link: { openOnClick: false, autolink: true, protocols: ["http", "https", "mailto"] } }),
      RememberingCodeBlock.configure({ lowlight }),
      teamsMarkdown,
      TextStyleKit.configure({ fontFamily: false, lineHeight: false }),
      TableKit.configure({ table: { resizable: false } }),
      Placeholder.configure({ placeholder: placeholder ?? "" }),
      MentionNode.configure({ suggestion: mentionSuggestion(() => items.current, suggesting, share) }),
      ContactNode,
      emojiShortcuts(suggesting),
      CustomEmojiNode,
      teamsFormatKeys(() => t("composer.format.linkPrompt")),
      ...(checklist ? checklistExtensions((text) => t("notes.item", { text })) : []),
    ],
    content: initialHtml,
    editable: !disabled,
    editorProps: {
      // Spelling (T-688; Microsoft Support "Format a message in Microsoft Teams", read 2026-12-15: "Teams underlines spelling errors in red
      // as you type." / "Right-click the error to see a list of suggested corrections."): the browser's own checker, in the person's language.
      attributes: { "aria-label": label, role: "textbox", "aria-multiline": "true", class: "bc-rich-content", spellcheck: "true", lang: i18n.language },
      ...(checklist ? { transformPastedHTML: withoutTaskMarks } : {}),
      // A pasted screenshot or a dropped file becomes an attachment instead of being inserted into the text.
      // The messaging policy may forbid pasting images copied from web pages (T-643); the paste then does nothing but say so.
      handlePaste: (_view, event) => {
        if (!pasteInternet.current && event.clipboardData
          && pastedInternetImage(Array.from(event.clipboardData.files), event.clipboardData.getData("text/html"))) {
          setBlocked(true);
          return true;
        }
        setBlocked(false);
        return takeFiles(event.clipboardData?.files);
      },
      handleDrop: (_view, event) => takeFiles((event as DragEvent).dataTransfer?.files),
      handleKeyDown: (_view, event) => {
        if (!event.isComposing && !suggesting.current && event.key === "Enter"
          && (event.ctrlKey || event.metaKey || (enter.current && !event.shiftKey && !event.altKey))) {
          submit.current?.();
          return true;
        }

        return false;
      },
    },
    onUpdate: ({ editor: current }) => onChange(current.isEmpty ? "" : current.getHTML(), current.getText({ blockSeparator: "\n" })),
  });

  useEffect(() => { editor?.setEditable(!disabled); }, [disabled, editor]);
  // TipTap's own autofocus runs before the box is on the page.
  useEffect(() => {
    if (!autoFocus || !editor) return;
    const timer = window.setTimeout(() => { if (!editor.isDestroyed) editor.commands.focus("end"); }, 0);
    return () => window.clearTimeout(timer);
  }, [autoFocus, editor]);

  useImperativeHandle(ref, () => ({
    insertText: (text) => { editor?.chain().focus().insertContent(text).run(); },
    insertCustomEmoji: (key, name) => {
      editor?.chain().focus().insertContent([{ type: "customEmoji", attrs: { id: key, label: `:${name}:` } }, { type: "text", text: " " }]).run();
    },
    clear: () => { editor?.commands.clearContent(true); },
    take: () => {
      const kept = editor?.getJSON();
      editor?.commands.clearContent(true);
      return () => {
        if (!editor || editor.isDestroyed || !kept) return;
        if (editor.isEmpty) editor.commands.setContent(kept, { emitUpdate: true });
        else editor.commands.insertContentAt(0, kept.content ?? []);
      };
    },
    insertContacts: (people) => {
      editor?.chain().focus().insertContent(people.flatMap((person, index) => [
        ...(index > 0 ? [{ type: "text", text: ", " }] : []), { type: "contact", attrs: { id: person.id, label: person.label } }]).concat([{ type: "text", text: " " }])).run();
    },
    focus: () => { editor?.commands.focus(); },
    merge: (before, after) => {
      if (!editor || editor.isDestroyed) return true;
      if (editor.view.composing) return false;
      const tr = editor.state.tr;
      mergeInto(tr, createDocument(before, editor.schema), createDocument(after, editor.schema));
      if (!tr.docChanged) return true;
      // Words put in where I am writing go behind my caret, not in front of what I type next.
      const { selection } = editor.state;
      if (selection instanceof TextSelection) {
        tr.setSelection(TextSelection.between(tr.doc.resolve(tr.mapping.map(selection.anchor, -1)), tr.doc.resolve(tr.mapping.map(selection.head, -1))));
      }
      editor.view.dispatch(tr.setMeta("addToHistory", false));
      return true;
    },
    merger: () => {
      const schema = editor!.schema;
      return (before, after, mine) => getHTMLFromFragment(
        mergeNotes(createDocument(before, schema), createDocument(after, schema), createDocument(mine, schema)).content, schema);
    },
    codeBlock: () => { editor?.chain().focus().setCodeBlock(codeAttributes()).run(); },
  }), [editor]);

  // "Move focus to the toolbar in an edit field." Alt+F10 (T-435; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read
  // 2026-12-14): to the formatting toolbar's first button when it is shown; Esc there goes back to the text.
  return (
    <div className="bc-rich" onKeyDown={(event) => {
      const toolbar = event.currentTarget.querySelector<HTMLElement>(".bc-rich-toolbar");
      if (event.key === "F10" && event.altKey && !event.ctrlKey && !event.shiftKey && toolbar) {
        event.preventDefault();
        (toolbar.querySelector<HTMLElement>('[tabindex="0"]') ?? toolbar.querySelector<HTMLElement>(TOOLBAR_ITEMS))?.focus();
      } else if (event.key === "Escape" && toolbar?.contains(event.target as Node)) {
        event.preventDefault();
        editor?.commands.focus();
      }
    }}>
      {showToolbar && editor && <Toolbar editor={editor} t={t} checklist={checklist} />}
      <EditorContent editor={editor} />
      {blocked && <p className="bc-composer-error" role="alert">{t("composer.internetImageBlocked")}</p>}
    </div>
  );
});

/** The highlight (T-336) on the selection, by name; empty when none of BlueChat's highlights. */
function highlightOf(editor: Editor): HighlightName | "" {
  const colour = colourChannels(String(editor.getAttributes("textStyle").backgroundColor ?? ""));
  return (Object.keys(highlights) as HighlightName[]).find((name) => colourChannels(highlights[name]) === colour) ?? "";
}


/** The controls of a toolbar that the arrows and Tab stop at. */
const TOOLBAR_ITEMS = "button:not(:disabled), select:not(:disabled), input:not(:disabled)";

/** Makes one control of a toolbar reachable by Tab (the given one, or the one at an index) and returns its index. */
export function rovingTabIndex(toolbar: HTMLElement | null, chosen: HTMLElement | number): number {
  if (!toolbar) return -1;
  const items = [...toolbar.querySelectorAll<HTMLElement>(TOOLBAR_ITEMS)];
  let at = typeof chosen === "number" ? chosen : items.indexOf(chosen);
  if (typeof chosen !== "number" && at < 0) return -1; // focus on something else in the toolbar: leave the stop where it is
  if (at < 0 || at >= items.length) at = 0;
  items.forEach((item, index) => { item.tabIndex = index === at ? 0 : -1; });
  return at;
}

/** Left and right arrows, Home and End move between a toolbar's controls (T-436), as a toolbar does; a list keeps its own arrows. */
export function moveInToolbar(event: React.KeyboardEvent<HTMLElement>): void {
  if (event.altKey || event.ctrlKey || event.metaKey || !["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
  const items = [...event.currentTarget.querySelectorAll<HTMLElement>(TOOLBAR_ITEMS)];
  const at = items.indexOf(event.target as HTMLElement);
  if (at < 0 || items.length === 0) return;
  const next = event.key === "Home" ? 0 : event.key === "End" ? items.length - 1
    : (at + (event.key === "ArrowRight" ? 1 : -1) + items.length) % items.length;
  event.preventDefault();
  items[next]!.focus();
}

function Toolbar({ editor, t, checklist }: { editor: Editor; t: (key: string) => string; checklist: boolean }) {
  const button = (key: string, icon: JSX.Element, active: boolean, run: () => void) => (
    <button key={key} type="button" className="bc-rich-tool" aria-label={t(`composer.format.${key}`)} aria-pressed={active}
      onMouseDown={(event) => event.preventDefault()} onClick={run}>{icon}</button>
  );
  const chain = () => editor.chain().focus();
  // One stop for Tab (T-437): the control last used keeps tabindex 0, the others -1, so the arrows (T-436) move inside.
  const bar = useRef<HTMLDivElement>(null);
  const current = useRef(0);
  useEffect(() => { rovingTabIndex(bar.current, current.current); });
  return (
    <div className="bc-rich-toolbar" role="toolbar" aria-label={t("composer.format.label")} aria-orientation="horizontal" onKeyDown={moveInToolbar}
      ref={bar} onFocus={(event) => { const at = rovingTabIndex(event.currentTarget, event.target as HTMLElement); if (at >= 0) current.current = at; }}>
      {button("bold", <BoldOutlined />, editor.isActive("bold"), () => chain().toggleBold().run())}
      {button("italic", <ItalicOutlined />, editor.isActive("italic"), () => chain().toggleItalic().run())}
      {button("underline", <UnderlineOutlined />, editor.isActive("underline"), () => chain().toggleUnderline().run())}
      {button("strike", <StrikethroughOutlined />, editor.isActive("strike"), () => chain().toggleStrike().run())}
      <select className="bc-rich-select" aria-label={t("composer.format.size")} value={fontSizeOf(editor)}
        onChange={(event) => { const size = event.target.value; if (size) chain().setFontSize(size).run(); else chain().unsetFontSize().run(); }}>
        <option value="12px">{t("composer.format.small")}</option>
        <option value="">{t("composer.format.normal")}</option>
        <option value="20px">{t("composer.format.large")}</option>
      </select>
      <label className="bc-rich-tool" title={t("composer.format.color")}>
        <FontColorsOutlined aria-hidden="true" />
        <input type="color" aria-label={t("composer.format.color")} className="bc-rich-color" onChange={(event) => chain().setColor(event.target.value).run()} />
      </label>
      <select className="bc-rich-select" aria-label={t("composer.format.highlight")} value={highlightOf(editor)}
        onChange={(event) => {
          const name = event.target.value as HighlightName | "";
          if (name) chain().setBackgroundColor(highlights[name]).run(); else chain().unsetBackgroundColor().run();
        }}>
        <option value="">{t("composer.format.highlightNone")}</option>
        {(Object.keys(highlights) as HighlightName[]).map((name) => <option key={name} value={name}>{t(`composer.format.highlight_${name}`)}</option>)}
      </select>
      <select className="bc-rich-select" aria-label={t("composer.format.heading")} value={headingOf(editor)}
        onChange={(event) => { const level = Number(event.target.value); if (level) chain().toggleHeading({ level: level as 1 | 2 | 3 }).run(); else chain().setParagraph().run(); }}>
        <option value="0">{t("composer.format.paragraph")}</option>
        <option value="1">{t("composer.format.heading1")}</option>
        <option value="2">{t("composer.format.heading2")}</option>
        <option value="3">{t("composer.format.heading3")}</option>
      </select>
      {button("bulletList", <UnorderedListOutlined />, editor.isActive("bulletList"), () => chain().toggleBulletList().run())}
      {button("orderedList", <OrderedListOutlined />, editor.isActive("orderedList"), () => chain().toggleOrderedList().run())}
      {checklist && button("checklist", <CheckSquareOutlined />, editor.isActive("taskList"), () => chain().toggleTaskList().run())}
      {checklist && button("mention", <span aria-hidden="true">@</span>, false, () => {
        // Typing "@" opens the list of people; it needs a space before it unless it starts the line.
        const { $from } = editor.state.selection;
        const before = $from.parent.textBetween(0, $from.parentOffset, undefined, " ");
        chain().insertContent(before === "" || /\s$/.test(before) ? "@" : " @").run();
      })}
      {button("quote", <span aria-hidden="true">❝</span>, editor.isActive("blockquote"), () => chain().toggleBlockquote().run())}
      {button("codeBlock", <CodeOutlined />, editor.isActive("codeBlock"), () => chain().toggleCodeBlock(codeAttributes()).run())}
      {editor.isActive("codeBlock") && <select className="bc-rich-select" aria-label={t("composer.format.codeLanguage")}
        value={(editor.getAttributes("codeBlock").language as string | null) ?? ""}
        onChange={(event) => { rememberCodeLanguage(event.target.value || null); chain().updateAttributes("codeBlock", { language: event.target.value || null }).run(); }}>
        <option value="">{t("composer.format.codeAuto")}</option>
        {CODE_LANGUAGES.map((language) => <option key={language} value={language}>{language}</option>)}
      </select>}
      {button("table", <TableOutlined />, editor.isActive("table"), () => chain().insertTable({ rows: 2, cols: 2, withHeaderRow: true }).run())}
      {button("link", <LinkOutlined />, editor.isActive("link"), () => askLink(editor, t("composer.format.linkPrompt")))}
    </div>
  );
}

function fontSizeOf(editor: Editor): string {
  const size = editor.getAttributes("textStyle").fontSize as string | undefined;
  return size === "12px" || size === "20px" ? size : "";
}

function headingOf(editor: Editor): string {
  for (const level of [1, 2, 3]) if (editor.isActive("heading", { level })) return String(level);
  return "0";
}

/** A small list under the caret while typing @name; arrows choose, Enter or Tab inserts, Escape closes. */
const SHARE_CONTACT = "\u0000share-contact";

function mentionSuggestion(source: () => MentionItem[], open: { current: boolean }, share: { current: { run?: () => void; label: string } }) {
  return {
    items: ({ query }: { query: string }) => {
      const q = query.toLocaleLowerCase();
      const people = source().filter((item) => item.label.toLocaleLowerCase().includes(q)).slice(0, 8);
      // "type @. Select Share someone's contact info." (T-750): first in the list while nothing or only its own words are typed.
      const offer = share.current.run && share.current.label && (q === "" || share.current.label.toLocaleLowerCase().includes(q));
      return offer ? [{ id: SHARE_CONTACT, label: share.current.label }, ...people] : people;
    },
    render: () => suggestionList<MentionItem>((item) => item.label, (props, item) => {
      if (item.id !== SHARE_CONTACT) { props.command({ id: item.id, label: item.label }); return; }
      props.editor.chain().focus().deleteRange(props.range).run();
      share.current.run?.();
    }, open, (option, item) => { if (item.id === SHARE_CONTACT) option.classList.add("bc-mention-share-contact"); }),
  };
}

/**
 * Emoji shortcuts (T-049): ":" and two or more letters of an emoji's name list matching emoji under the caret; Enter or Tab puts the emoji
 * in place of ":name". Microsoft Support "What's new in Microsoft Teams" (August-September 2026, read 2026-12-13): typing a word after a
 * colon in the compose box finds and adds an emoji. Only after a space or at the start of a line, so "10:30" stays as typed. The
 * organisation's emojis are offered too, shown by name (":name:").
 */
function emojiShortcuts(open: { current: boolean }) {
  return Extension.create({
    name: "emojiShortcuts",
    addProseMirrorPlugins() {
      return [Suggestion<EmojiSuggestion>({
        editor: this.editor,
        char: ":",
        pluginKey: new PluginKey("emojiShortcuts"),
        // The organisation's own emojis too, when it allows them (T-062); without them the Unicode ones still come.
        items: async ({ query }) => searchEmoji(query, 8, await loadCustomEmojis().then((library) => (library.enabled ? library.emojis : []), () => [])),
        command: ({ editor, range, props }) => {
          editor.chain().focus().insertContentAt(range, props.custom
            ? [{ type: "customEmoji", attrs: { id: props.custom, label: `:${props.name}:` } }, { type: "text", text: " " }] : `${props.emoji} `).run();
        },
        render: () => suggestionList<EmojiSuggestion>((item) => (item.custom ? item.emoji : `${item.emoji} ${item.name}`), (props, item) => props.command(item), open,
          (option, item) => void showEmojiPicture(option, item)),
      })];
    },
  });
}

/** An organisation emoji's suggestion shows its picture before its name (cached for the page, like in messages); a Unicode one, or a
 * picture that cannot be loaded, leaves the name alone. */
export async function showEmojiPicture(option: HTMLElement, item: EmojiSuggestion, load: (key: string) => Promise<string> = customEmojiImage) {
  if (!item.custom) return;
  try {
    const url = await load(item.custom);
    const image = document.createElement("img");
    image.src = url;
    image.alt = "";
    image.className = "bc-mention-emoji";
    option.prepend(image);
  } catch {
    // The name is enough.
  }
}

/** Where a suggestion list goes (T-982): under the caret, moved in from the right edge of a narrow screen, and above the line when there is
 * no room below it. */
export function placeList(caret: { left: number; top: number; bottom: number }, list: { width: number; height: number }, screen: { width: number; height: number }) {
  const [edge, gap] = [8, 4];
  const above = caret.top - gap - list.height;
  return {
    left: Math.max(edge, Math.min(caret.left, screen.width - edge - list.width)),
    top: caret.bottom + gap + list.height > screen.height - edge && above >= edge ? above : caret.bottom + gap,
  };
}

/** A small list under the caret for a suggestion; arrows choose, Enter or Tab picks, Escape closes. */
function suggestionList<T>(labelOf: (item: T) => string, pick: (props: SuggestionProps<T>, item: T) => void, open: { current: boolean },
  decorate?: (option: HTMLLIElement, item: T) => void) {
  let list: HTMLUListElement | null = null;
  let selected = 0;
  let current: SuggestionProps<T> | null = null;
  const draw = () => {
    if (!list || !current) return;
    list.replaceChildren(...current.items.map((item, index) => {
      const option = document.createElement("li");
      option.textContent = labelOf(item);
      option.setAttribute("role", "option");
      option.setAttribute("aria-selected", String(index === selected));
      option.addEventListener("mousedown", (event) => { event.preventDefault(); if (current) pick(current, item); });
      decorate?.(option, item);
      return option;
    }));
    const rect = current.clientRect?.();
    if (rect) {
      list.style.left = `${rect.left + window.scrollX}px`;
      list.style.top = `${rect.bottom + window.scrollY + 4}px`;
    }
    list.hidden = current.items.length === 0;
    // With nothing to choose the keys belong to the message again: Enter after ":)" or an unknown name made a new line instead of sending (BUG-312).
    open.current = !list.hidden;
    if (!rect || list.hidden) return;
    const at = placeList(rect, list.getBoundingClientRect(), { width: window.innerWidth, height: window.innerHeight });
    list.style.left = `${at.left + window.scrollX}px`;
    list.style.top = `${at.top + window.scrollY}px`;
  };
  return {
    onStart: (props: SuggestionProps<T>) => {
      current = props;
      selected = 0;
      list = document.createElement("ul");
      list.className = "bc-mention-list";
      list.setAttribute("role", "listbox");
      document.body.append(list);
      draw();
    },
    onUpdate: (props: SuggestionProps<T>) => { current = props; selected = Math.min(selected, Math.max(0, props.items.length - 1)); draw(); },
    onKeyDown: ({ event }: SuggestionKeyDownProps) => {
      if (!list || !current || current.items.length === 0) return false;
      if (event.key === "ArrowDown") { selected = (selected + 1) % current.items.length; draw(); return true; }
      if (event.key === "ArrowUp") { selected = (selected + current.items.length - 1) % current.items.length; draw(); return true; }
      if (event.key === "Enter" || event.key === "Tab") {
        const item = current.items[selected];
        if (item) pick(current, item);
        return true;
      }
      if (event.key === "Escape") { open.current = false; list?.remove(); list = null; return true; }
      return false;
    },
    onExit: () => { open.current = false; list?.remove(); list = null; current = null; },
  };
}
