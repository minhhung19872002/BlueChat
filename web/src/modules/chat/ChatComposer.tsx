import { useFileDrop } from "./useFileDrop";
import { ClockCircleOutlined, CloudOutlined, FontSizeOutlined, PaperClipOutlined, SendOutlined, SmileOutlined, BarChartOutlined, PictureOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { useTranslation } from "react-i18next";
import { nextDraftRevision } from "../../api/draftRevision";
import { EmojiPicker } from "./EmojiPicker";
import { isCustomEmoji, useCustomEmojis } from "../../api/customEmojis";
import { stickerMessage, type Sticker } from "../../api/stickers";
import { StickerPicker } from "./StickerPicker";
import { ClipRecorder } from "./ClipRecorder";
import { RichEditor, type MentionItem, type RichEditorHandle } from "./RichEditor";
import { MentionedStatusNotes } from "../../presence/PeerStatusNote";
import { chooseStatus } from "../../presence/StatusMenu";
import { Availability } from "../../api/presence";
import { useSession } from "../../store/session";
import { ApiError } from "../../api/errors";
import "./ChatComposer.css";
import { CloudFilePicker, type CloudFile } from "./CloudFilePicker";
import type { FileHit } from "../../api/types";

export interface ComposedMessage {
  /** Plain text of the message (what search, previews and quotes use). */
  text: string;
  /** Rich body from the editor; empty when there is no text. The server sanitises it. */
  html: string;
  files: File[];
  /** Files already in BlueChat chosen from "Attach files" (T-335): copied into this chat when sent. */
  cloudFiles?: CloudFile[];
  /** 0 standard, 1 important, 2 urgent (server numbering). */
  importance: number;
  /** Revision of the last draft save of this text, so the server ignores a save of it that arrives after the send. */
  draftRevision: number;
}

/** One command of the "/" menu: its name, what it does, and doing it. */
export interface ComposerCommand { name: string; label: string; run: () => void }

/** The window event that opens the keyboard shortcuts (the /shortcuts command). */
export const OPEN_SHORTCUTS = "bc:open-shortcuts";

const STATUS_COMMANDS = [
  { name: "available", status: Availability.Available }, { name: "away", status: Availability.Away }, { name: "brb", status: Availability.BeRightBack },
  { name: "busy", status: Availability.Busy }, { name: "dnd", status: Availability.DoNotDisturb }, { name: "offline", status: Availability.Offline },
] as const;

interface ChatComposerProps {
  onSend: (message: ComposedMessage) => void | Promise<void>;
  onTyping?: () => void | Promise<void>;
  hint?: string;
  attachmentsEnabled?: boolean;
  /** Body and importance restored from the saved draft of this chat. */
  initialHtml?: string;
  initialImportance?: number;
  /** Grows each time the saved draft of this chat disappears elsewhere (sent from another tab or device). Unless there is
   * typing here that is not saved yet, the composer then empties too. */
  draftClearedSignal?: number;
  /** Called a moment after typing stops, so the draft can be saved for the user's other devices. */
  onDraftChange?: (text: string, importance: number, html: string, revision: number) => void;
  /** Offer the importance choice (standard, important, urgent). */
  importanceEnabled?: boolean;
  /** Offer "send later": the message goes to this callback with the chosen time instead of onSend. */
  onSchedule?: (message: ComposedMessage, sendAt: Date) => void | Promise<void>;
  /** People who can be mentioned with @. */
  mentionItems?: MentionItem[];
  /** Commands of this chat for the "/" menu (T-114): mute, hide and the like. */
  commands?: ComposerCommand[];
  /** Offers making a poll (T-041). */
  onCreatePoll?: () => void;
  /** Offers files already in BlueChat besides those on this device (T-335): how to list them. */
  loadCloudFiles?: () => Promise<FileHit[]>;
}

/** At most this many files on one message (the server's limit). */
const MAX_FILES = 10;

const DRAFT_SAVE_DELAY_MS = 800;

const emojis = ["😀", "😊", "👍", "❤️", "🎉", "👀"];

/** Reusable composer. The caller owns delivery; a failed delivery leaves the draft intact. */
export function ChatComposer({ onSend, onTyping, hint, attachmentsEnabled = true, initialHtml = "", initialImportance = 0, draftClearedSignal = 0, onDraftChange, importanceEnabled = false, onSchedule, mentionItems, onCreatePoll, commands = [], loadCloudFiles }: ChatComposerProps) {
  const [cloud, setCloud] = useState<CloudFile[]>([]);
  const [showCloud, setShowCloud] = useState(false);
  // Urgent messages, as the messaging policy allows (BUG-133).
  const urgentAllowed = useSession((state) => state.me?.urgentMessages) !== false;
  const { t } = useTranslation();
  const editor = useRef<RichEditorHandle>(null);
  const [body, setBody] = useState({ html: initialHtml, text: textOf(initialHtml) });
  const [importance, setImportance] = useState(initialImportance);
  const [scheduling, setScheduling] = useState(false);
  const [sendAt, setSendAt] = useState("");
  const [expanded, setExpanded] = useState(false);
  const draftTimer = useRef<number>();
  const [files, setFiles] = useState<File[]>([]);
  const [showEmoji, setShowEmoji] = useState(false);
  const [allEmoji, setAllEmoji] = useState(false);
  const [showStickers, setShowStickers] = useState(false);
  const [recordingClip, setRecordingClip] = useState(false);
  // The organisation's emojis go into the text too (T-062), loaded when the full picker opens.
  const customLibrary = useCustomEmojis(allEmoji);
  const [sending, setSending] = useState(false);
  // false, true (it failed), or the server's reason when it refused the message (BUG-136: a DLP policy, a barrier…).
  const [failed, setFailed] = useState<boolean | string>(false);
  const inFlight = useRef(false);
  const lastTypingAt = useRef(0);
  const fileInput = useRef<HTMLInputElement>(null);
  const latest = useRef(body);
  latest.current = body;

  const pendingDraft = useRef<(() => void) | null>(null);
  const clearedSeen = useRef(draftClearedSignal);
  useEffect(() => {
    if (draftClearedSignal === clearedSeen.current) return;
    clearedSeen.current = draftClearedSignal;
    if (!pendingDraft.current) editor.current?.clear();
  }, [draftClearedSignal]);
  // Leaving the chat (or the page) saves a draft that was still waiting for the typing pause.
  useEffect(() => () => {
    if (draftTimer.current) window.clearTimeout(draftTimer.current);
    pendingDraft.current?.();
  }, []);

  function scheduleDraftSave(text: string, level: number, html: string) {
    if (!onDraftChange) return;
    if (draftTimer.current) window.clearTimeout(draftTimer.current);
    // Revisions grow with each change, so the server can drop saves that arrive out of order.
    const revision = nextDraftRevision();
    const save = () => { pendingDraft.current = null; onDraftChange(text, level, html, revision); };
    pendingDraft.current = save;
    draftTimer.current = window.setTimeout(save, DRAFT_SAVE_DELAY_MS);
  }

  // "/" at the start of the box lists the commands (T-114); Microsoft: "In the message box, type / to open the list of
  // available commands" (support.microsoft.com/en-us/article/use-commands-in-teams-88f61508-284d-417f-a53d-9e082164050b,
  // read 2026-12-06).
  const allCommands: ComposerCommand[] = [
    ...STATUS_COMMANDS.map(({ name, status }) => ({ name, label: t(`search.command.${name}`), run: () => void chooseStatus(status).catch(() => undefined) })),
    { name: "reset", label: t("composer.command.reset"), run: () => void chooseStatus(null).catch(() => undefined) },
    { name: "code", label: t("composer.command.code"), run: () => editor.current?.codeBlock() },
    // "/record": "Record a video clip" (same page, read again 2026-12-14; T-466).
    ...(attachmentsEnabled ? [{ name: "record", label: t("composer.command.record"), run: () => setRecordingClip(true) }] : []),
    ...(onSchedule ? [{ name: "schedulemessage", label: t("composer.command.schedulemessage"), run: () => setScheduling(true) }] : []),
    { name: "shortcuts", label: t("composer.command.shortcuts"), run: () => window.dispatchEvent(new Event(OPEN_SHORTCUTS)) },
    { name: "goto", label: t("search.command.goto"), run: () => window.dispatchEvent(new Event("bc:goto")) },
    ...commands,
  ];
  const typed = /^\/(\w*)$/.exec(body.text.trim())?.[1]?.toLowerCase();
  const matching = typed === undefined ? [] : allCommands.filter((command) => command.name.startsWith(typed));
  function runCommand(command: ComposerCommand) {
    editor.current?.clear();
    setBody({ html: "", text: "" });
    command.run();
  }

  async function send() {
    const text = latest.current.text.trim();
    const exact = allCommands.find((command) => `/${command.name}` === text.toLowerCase());
    if (exact && files.length === 0) { runCommand(exact); return; }
    if (inFlight.current || (!text && (!attachmentsEnabled || files.length + cloud.length === 0))) return;
    inFlight.current = true;
    setSending(true);
    setFailed(false);
    const message = { text, html: text ? latest.current.html : "", files, ...(cloud.length ? { cloudFiles: cloud } : {}), importance, draftRevision: nextDraftRevision() };
    try {
      if (draftTimer.current) window.clearTimeout(draftTimer.current);
      pendingDraft.current = null;
      if (scheduling && onSchedule) {
        const when = new Date(sendAt);
        if (!sendAt || Number.isNaN(when.getTime()) || when.getTime() <= Date.now()) throw new Error("send_at_invalid");
        await onSchedule(message, when);
        setScheduling(false);
        setSendAt("");
      } else {
        await onSend(message);
      }
      editor.current?.clear();
      setBody({ html: "", text: "" });
      setImportance(0);
      setFiles([]);
      setCloud([]);
      setShowEmoji(false);
    } catch (error) {
      setFailed(refusal(error));
    } finally {
      inFlight.current = false;
      setSending(false);
    }
  }

  // A sticker goes at once, as a message of its own (docs/00 D82); what is being typed stays in the box.
  async function sendSticker(sticker: Sticker) {
    if (inFlight.current) return;
    inFlight.current = true;
    setSending(true);
    setFailed(false);
    try {
      await onSend({ ...stickerMessage(sticker), files: [], importance: 0, draftRevision: 0 });
      setShowStickers(false);
    } catch (error) {
      setFailed(refusal(error));
    } finally {
      inFlight.current = false;
      setSending(false);
    }
  }

  function submit(event: FormEvent) { event.preventDefault(); void send(); }

  function addFiles(chosen: File[]) {
    setFiles((current) => [...current, ...chosen]);
  }

  // Files dropped anywhere on the composer are attached too.
  const fileDrop = useFileDrop<HTMLFormElement>(attachmentsEnabled ? addFiles : undefined);

  function insertEmoji(emoji: string) {
    const custom = isCustomEmoji(emoji) ? customLibrary?.emojis.find((item) => item.key === emoji) : undefined;
    if (custom) editor.current?.insertCustomEmoji(custom.key, custom.name);
    else if (!isCustomEmoji(emoji)) editor.current?.insertText(emoji);
    setShowEmoji(false);
  }

  function changeBody(html: string, text: string) {
    setBody({ html, text });
    scheduleDraftSave(text, importance, html);
    const now = Date.now();
    if (!text.trim() || !onTyping || now - lastTypingAt.current < 2_000) return;
    lastTypingAt.current = now;
    void Promise.resolve(onTyping()).catch(() => undefined);
  }

  return (
    <form className={`bc-composer ${expanded ? "is-expanded" : ""}${fileDrop.over ? " bc-file-over" : ""}`} onSubmit={submit} aria-label={t("composer.label")}
      {...fileDrop.props}
      // Ctrl+Enter sends from anywhere in the composer (the time field when scheduling, the importance list); the editor
      // handles it itself and marks the event as handled.
      onKeyDown={(event) => {
        if (event.defaultPrevented || event.nativeEvent.isComposing) return;
        // From the "Compose" list (T-420; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14): "Expand compose
        // box." Ctrl+Shift+X, "Attach file." Alt+Shift+O, "Mark message as important." Ctrl+Shift+I (important, or back to standard).
        const mod = event.ctrlKey || event.metaKey;
        // Alt+F10 (T-435): the formatting toolbar, opened first when it is closed (the editor moves the focus when it is shown).
        if (event.key === "F10" && event.altKey && !mod && !event.shiftKey && !expanded) {
          event.preventDefault();
          setExpanded(true);
          const form = event.currentTarget;
          window.setTimeout(() => form.querySelector<HTMLElement>(".bc-rich-toolbar button, .bc-rich-toolbar select")?.focus(), 0);
          return;
        }
        if (mod && event.shiftKey && !event.altKey && event.code === "KeyX") {
          event.preventDefault();
          setExpanded((value) => !value);
          return;
        }
        // "Open video recorder." Alt+Shift+E (T-462).
        if (event.altKey && event.shiftKey && !mod && event.code === "KeyE" && attachmentsEnabled && !sending) {
          event.preventDefault();
          setRecordingClip(true);
          return;
        }
        if (event.altKey && event.shiftKey && !mod && event.code === "KeyO" && attachmentsEnabled && !sending) {
          event.preventDefault();
          fileInput.current?.click();
          return;
        }
        if (mod && event.shiftKey && !event.altKey && event.code === "KeyI" && importanceEnabled && !sending) {
          event.preventDefault();
          const level = importance === 0 ? 1 : 0;
          setImportance(level);
          scheduleDraftSave(latest.current.text, level, latest.current.html);
          return;
        }
        if (!mod || event.key !== "Enter") return;
        event.preventDefault();
        void send();
      }}>
      {matching.length > 0 && <ul className="bc-composer-commands" role="listbox" aria-label={t("composer.commands")}>
        {matching.map((command) => <li key={command.name} role="option" aria-selected="false">
          <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => runCommand(command)}><strong>/{command.name}</strong><span>{command.label}</span></button>
        </li>)}
      </ul>}
      <MentionedStatusNotes html={body.html} nameOf={(userId) => mentionItems?.find((item) => item.id === userId)?.label ?? ""} />
      <RichEditor ref={editor} label={t("composer.label")} placeholder={t("composer.placeholder")} initialHtml={initialHtml} disabled={sending}
        mentionItems={mentionItems} showToolbar={expanded} enterSends={!expanded} onChange={changeBody} onSubmit={() => void send()}
        onFiles={attachmentsEnabled ? addFiles : undefined} />
      {attachmentsEnabled && files.length > 0 && <ul className="bc-composer-attachments">{files.map((file, index) => <li key={`${file.name}-${index}`}><PaperClipOutlined aria-hidden="true" /> {file.name}<button type="button" disabled={sending} onClick={() => setFiles((current) => current.filter((_, i) => i !== index))} aria-label={t("composer.removeFile", { name: file.name })}>×</button></li>)}</ul>}
      {attachmentsEnabled && cloud.length > 0 && <ul className="bc-composer-attachments">{cloud.map((file) => <li key={file.fileId}><CloudOutlined aria-hidden="true" /> {file.name}<button type="button" disabled={sending} onClick={() => setCloud((current) => current.filter((x) => x.fileId !== file.fileId))} aria-label={t("composer.removeFile", { name: file.name })}>×</button></li>)}</ul>}
      {showCloud && loadCloudFiles && <CloudFilePicker load={loadCloudFiles} max={Math.max(0, MAX_FILES - files.length - cloud.length)} onClose={() => setShowCloud(false)}
        onPick={(picked) => { setCloud((current) => [...current, ...picked.filter((file) => !current.some((x) => x.fileId === file.fileId))]); setShowCloud(false); }} />}
      {showEmoji && <div className="bc-composer-emoji" role="group" aria-label={t("composer.chooseEmoji")}>{emojis.map((emoji) => <button key={emoji} type="button" disabled={sending} onClick={() => insertEmoji(emoji)} aria-label={t("composer.insertEmoji", { emoji })}>{emoji}</button>)}
        <button type="button" disabled={sending} aria-expanded={allEmoji} onClick={() => setAllEmoji((open) => !open)}>{t("composer.moreEmoji")}</button></div>}
      {showEmoji && allEmoji && <EmojiPicker label={t("composer.chooseEmoji")} custom onClose={() => setAllEmoji(false)} onPick={(emoji) => insertEmoji(emoji)} />}
      {recordingClip && <ClipRecorder onDone={(file) => addFiles([file])} onClose={() => { setRecordingClip(false); editor.current?.focus(); }} />}
      {showStickers && <StickerPicker disabled={sending} onClose={() => setShowStickers(false)} onPick={(sticker) => void sendSticker(sticker)} />}
      {failed && <p className="bc-composer-error" role="alert">{typeof failed === "string" ? `${failed} ${t("composer.draftKept")}` : t("composer.sendFailed")}</p>}
      <div className="bc-composer-footer">
        <div className="bc-composer-actions">
          <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.format.toggle")} aria-pressed={expanded} onClick={() => setExpanded((value) => !value)}><FontSizeOutlined aria-hidden="true" /></button>
          <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseEmoji")} aria-expanded={showEmoji} onClick={() => setShowEmoji((value) => !value)}><SmileOutlined aria-hidden="true" /></button>
          {!onSchedule || !scheduling ? <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("sticker.title")} aria-expanded={showStickers} onClick={() => setShowStickers((value) => !value)}><PictureOutlined aria-hidden="true" /></button> : null}
          {attachmentsEnabled && <><button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseFile")} onClick={() => fileInput.current?.click()}><PaperClipOutlined aria-hidden="true" /></button>
          <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("clip.title")} title="Alt+Shift+E" aria-expanded={recordingClip}
            onClick={() => setRecordingClip((open) => !open)}><VideoCameraOutlined aria-hidden="true" /></button>
          {loadCloudFiles && !scheduling && <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.cloudFiles")} aria-expanded={showCloud}
            onClick={() => setShowCloud((open) => !open)}><CloudOutlined aria-hidden="true" /></button>}
          <input ref={fileInput} type="file" multiple className="bc-visually-hidden" aria-label={t("composer.files")} disabled={sending} onChange={(event) => { const chosen = Array.from(event.currentTarget.files ?? []); setFiles((current) => [...current, ...chosen]); event.currentTarget.value = ""; }} /></>}
          {importanceEnabled && <select className="bc-composer-importance" aria-label={t("composer.importance")} value={importance} disabled={sending}
            onChange={(event) => { const level = Number(event.target.value); setImportance(level); scheduleDraftSave(latest.current.text, level, latest.current.html); }}>
            <option value={0}>{t("composer.standard")}</option>
            <option value={1}>{t("composer.important")}</option>
            {urgentAllowed && <option value={2}>{t("composer.urgent")}</option>}
          </select>}
          {onCreatePoll && <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("poll.new")} onClick={onCreatePoll}><BarChartOutlined aria-hidden="true" /></button>}
          {onSchedule && <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.sendLater")} aria-pressed={scheduling} onClick={() => setScheduling((value) => !value)}><ClockCircleOutlined aria-hidden="true" /></button>}
          {scheduling && <input className="bc-composer-importance" type="datetime-local" aria-label={t("composer.sendAt")} value={sendAt} disabled={sending} onChange={(event) => setSendAt(event.target.value)} />}
          {hint && <span>{hint}</span>}
        </div>
        <button className="bc-composer-send" type="submit" disabled={sending || (!body.text.trim() && (!attachmentsEnabled || files.length + cloud.length === 0))}><SendOutlined aria-hidden="true" /> {t(scheduling ? "composer.schedule" : "composer.send")}</button>
      </div>
    </form>
  );
}

function textOf(html: string): string {
  if (!html) return "";
  const template = document.createElement("template");
  template.innerHTML = html;
  return template.content.textContent ?? "";
}

/** The server's reason for refusing a message (a 4xx with a title), or true when it simply failed. */
function refusal(error: unknown): boolean | string {
  return error instanceof ApiError && error.status >= 400 && error.status < 500 && error.title ? error.title : true;
}
