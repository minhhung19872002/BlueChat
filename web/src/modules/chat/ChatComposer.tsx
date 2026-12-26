import { useFileDrop } from "./useFileDrop";
import { usePresence } from "../../presence/presenceStore";
import { ClockCircleOutlined, CloudOutlined, CodeOutlined, FontSizeOutlined, PlusOutlined, PaperClipOutlined, SendOutlined, SmileOutlined, BarChartOutlined, TrophyOutlined, PictureOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { useShareContact } from "./useShareContact";
import { MarkdownEditor, readComposeMode, writeComposeMode } from "./MarkdownEditor";
import { useTranslation } from "react-i18next";
import { nextDraftRevision } from "../../api/draftRevision";
import { onLeaving } from "../../api/leaving";
import { heldFiles, holdFiles } from "./heldFiles";
import { EmojiPicker } from "./EmojiPicker";
import { isCustomEmoji, useCustomEmojis } from "../../api/customEmojis";
import { stickerMessage, type Sticker } from "../../api/stickers";
import { StickerPicker } from "./StickerPicker";
import { useAskBeforeLeaving } from "./useAskBeforeLeaving";
import { ClipRecorder } from "./ClipRecorder";
import { useClipKinds } from "./clipKinds";
import { CommandList, exactCommand, matchingCommands, statusCommands, windowCommands, type ComposerCommand } from "./composerCommands";
import { RichEditor, type MentionItem, type RichEditorHandle } from "./RichEditor";
import { MentionedStatusNotes } from "../../presence/PeerStatusNote";
import { altTextOf, setAltText } from "../../api/altText";
import { AltTextForm } from "./AltTextForm";
import { useSession } from "../../store/session";
import { ApiError } from "../../api/errors";
import "./ChatComposer.css";
import { CloudFilePicker, type CloudFile } from "./CloudFilePicker";
import type { FileHit, Person } from "../../api/types";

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

export { OPEN_SHORTCUTS, type ComposerCommand } from "./composerCommands";


interface ChatComposerProps {
  onSend: (message: ComposedMessage) => void | Promise<void>;
  onTyping?: () => void | Promise<void>;
  hint?: string;
  attachmentsEnabled?: boolean;
  /** The chat it writes to: what is attached there and not sent is found again when the chat is opened again (T-967). */
  chatId?: string;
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
  /** The other person of a one-on-one chat: while they are outside their work hours, scheduling is suggested (T-486). */
  suggestScheduleFor?: { userId: string; name: string };
  /** Commands of this chat for the "/" menu (T-114): mute, hide and the like. */
  commands?: ComposerCommand[];
  /** Offers making a poll (T-041). */
  onCreatePoll?: () => void;
  /** Offers sending praise here (T-537). */
  onPraise?: () => void;
  /** Offers files already in BlueChat besides those on this device (T-335): how to list them. */
  loadCloudFiles?: () => Promise<FileHit[]>;
  /** "Share someone's contact info" in the @ list (T-750): how to find people in the organisation. */
  /** The cursor is in the box when it opens (T-935). */
  autoFocus?: boolean;
  /** Each new value puts the cursor in the box (BUG-176). */
  focusSignal?: number;
  searchPeople?: (query: string) => Promise<Person[]>;
  /** Asked before anything is sent (T-993: a new chat needs people first); the caller says why not. */
  canSend?: () => boolean;
  /** What is written, at each change. */
  onText?: (html: string, text: string, importance: number) => void;
}

/** At most this many files on one message (the server's limit). */
const MAX_FILES = 10;

const DRAFT_SAVE_DELAY_MS = 800;

const emojis = ["😀", "😊", "👍", "❤️", "🎉", "👀"];

/** Reusable composer. The caller owns delivery; a failed delivery leaves the draft intact. */
export function ChatComposer({ chatId, onSend, onTyping, hint, attachmentsEnabled = true, initialHtml = "", initialImportance = 0, draftClearedSignal = 0, onDraftChange, importanceEnabled = false, onSchedule, mentionItems, suggestScheduleFor, onCreatePoll, onPraise, commands = [], loadCloudFiles, searchPeople, autoFocus = false, focusSignal = 0, canSend, onText }: ChatComposerProps) {
  const [cloud, setCloud] = useState<CloudFile[]>(() => heldFiles(chatId).cloud);
  const [showCloud, setShowCloud] = useState(false);
  // A phone keeps emoji and files in the row and puts the other tools behind "More" (T-922).
  const [toolsMore, setToolsMore] = useState(false);
  // Urgent messages, as the messaging policy allows (BUG-133).
  const urgentAllowed = useSession((state) => state.me?.urgentMessages) !== false;
  const { t, i18n } = useTranslation();
  const editor = useRef<RichEditorHandle>(null);
  const shareContact = useShareContact(editor, searchPeople);
  const [body, setBody] = useState({ html: initialHtml, text: textOf(initialHtml) });
  const [importance, setImportance] = useState(initialImportance);
  const [scheduling, setScheduling] = useState(false);
  const [sendAt, setSendAt] = useState("");
  const suggestionsOn = useSession((state) => state.settings.scheduleSendSuggestions !== false && state.me?.scheduleSendSuggestions !== false);
  const peer = usePresence(suggestionsOn ? suggestScheduleFor?.userId : undefined);
  const [suggestionDismissed, setSuggestionDismissed] = useState(false);
  const resumesAt = peer?.outsideWorkHours && peer.workResumesAt ? new Date(peer.workResumesAt) : null;
  // Microsoft: no suggestion for an important or urgent message, nor in the 30 minutes before their work hours.
  const suggestion = onSchedule && suggestScheduleFor && resumesAt && !scheduling && !suggestionDismissed && importance === 0 && body.text.trim()
    && resumesAt.getTime() - Date.now() > 30 * 60_000 ? resumesAt : null;
  const [expanded, setExpanded] = useState(false);
  // "Format in Markdown" / "Format in rich text" (T-852), kept across chats and channels.
  const [mode, setModeState] = useState(readComposeMode);
  const setMode = (next: "rich" | "markdown") => { setModeState(next); writeComposeMode(next); editor.current?.clear(); setBody({ html: "", text: "" }); };
  const draftTimer = useRef<number>();
  const [files, setFiles] = useState<File[]>(() => heldFiles(chatId).files);
  useEffect(() => holdFiles(chatId, files, cloud), [chatId, files, cloud]);
  // The image whose alt text is being written (T-707).
  const [describing, setDescribing] = useState<File | null>(null);
  const [showEmoji, setShowEmoji] = useState(false);
  const [allEmoji, setAllEmoji] = useState(false);
  const [showStickers, setShowStickers] = useState(false);
  const [recordingClip, setRecordingClip] = useState(false);
  // Clips my messaging policy allows in chats (T-633); none at all hides the recorder.
  const clipKinds = useClipKinds("chat");
  const clips = attachmentsEnabled && (clipKinds.video || clipKinds.audio);
  // The organisation's emojis go into the text too (T-062), loaded when the full picker opens.
  const customLibrary = useCustomEmojis(allEmoji);
  const [sending, setSending] = useState(false);
  // false, true (it failed), or the server's reason when it refused the message (BUG-136: a DLP policy, a barrier…).
  const [failed, setFailed] = useState<boolean | string>(false);
  const inFlight = useRef(false);
  // Messages on their way, one after the other in the order they were written (BUG-170).
  const [onTheWay, setOnTheWay] = useState(0);
  const queue = useRef<Promise<void>>(Promise.resolve());
  const taking = useRef(false);
  const lastSentAt = useRef(0);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const lastTypingAt = useRef(0);
  const fileInput = useRef<HTMLInputElement>(null);
  const latest = useRef(body);
  latest.current = body;
  const tellText = useRef(onText);
  tellText.current = onText;
  useEffect(() => tellText.current?.(body.html, body.text, importance), [body, importance]);

  const focusSeen = useRef(focusSignal);
  useEffect(() => {
    if (focusSignal === focusSeen.current) return;
    focusSeen.current = focusSignal;
    editor.current?.focus();
  }, [focusSignal]);

  const pendingDraft = useRef<(() => void) | null>(null);
  const clearedSeen = useRef(draftClearedSignal);
  useEffect(() => {
    if (draftClearedSignal === clearedSeen.current) return;
    clearedSeen.current = draftClearedSignal;
    // The server telling of the draft my own message took with it says nothing about what I have typed since.
    if (!pendingDraft.current && Date.now() - lastSentAt.current > 10_000) editor.current?.clear();
  }, [draftClearedSignal]);
  // Leaving the chat (or the page) saves a draft that was still waiting for the typing pause.
  useEffect(() => {
    const saveNow = () => {
      if (draftTimer.current) window.clearTimeout(draftTimer.current);
      pendingDraft.current?.();
    };
    const stop = onLeaving(saveNow);
    return () => { stop(); saveNow(); };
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
    ...statusCommands(t),
    { name: "code", label: t("composer.command.code"), run: () => editor.current?.codeBlock() },
    // "/record": "Record a video clip" (same page, read again 2026-12-14; T-466).
    ...(clips ? [{ name: "record", label: t("composer.command.record"), run: () => setRecordingClip(true) }] : []),
    ...(onSchedule ? [{ name: "schedulemessage", label: t("composer.command.schedulemessage"), run: () => setScheduling(true) }] : []),
    ...windowCommands(t),
    ...commands,
  ];
  const matching = matchingCommands(body.text, allCommands);
  function runCommand(command: ComposerCommand) {
    editor.current?.clear();
    setBody({ html: "", text: "" });
    command.run();
  }

  async function send() {
    const text = latest.current.text.trim();
    const exact = exactCommand(text, allCommands);
    if (exact && files.length === 0) { runCommand(exact); return; }
    if (inFlight.current || (!text && (!attachmentsEnabled || files.length + cloud.length === 0))) return;
    if (canSend && !canSend()) return;
    setFailed(false);
    const message = { text, html: text ? latest.current.html : "", files, ...(cloud.length ? { cloudFiles: cloud } : {}), importance, draftRevision: nextDraftRevision() };
    if (draftTimer.current) window.clearTimeout(draftTimer.current);
    pendingDraft.current = null;
    if (!scheduling || !onSchedule) { sendNow(message); return; }
    inFlight.current = true;
    setSending(true);
    try {
      const when = new Date(sendAt);
      if (!sendAt || Number.isNaN(when.getTime()) || when.getTime() <= Date.now()) throw new Error("send_at_invalid");
      await onSchedule(message, when);
      setScheduling(false);
      setSendAt("");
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

  // The box is free at once, to go on writing (BUG-170): what is typed while a message is on its way is the next one. A message that
  // could not be sent comes back into the box; if the chat was left meanwhile, it stays as the chat's draft.
  function sendNow(message: Parameters<typeof onSend>[0]) {
    const [level, picked, fromCloud, keepDraft] = [importance, files, cloud, onDraftChange];
    taking.current = true;
    const putBack = editor.current?.take();
    taking.current = false;
    lastSentAt.current = Date.now();
    latest.current = { html: "", text: "" };
    setBody({ html: "", text: "" });
    setImportance(0);
    setFiles([]);
    setCloud([]);
    setShowEmoji(false);
    setOnTheWay((count) => count + 1);
    queue.current = queue.current.then(() => onSend(message)).then(() => undefined, (error: unknown) => {
      if (!mounted.current) {
        if (message.text) keepDraft?.(message.text, level, message.html, nextDraftRevision());
        const since = heldFiles(chatId);
        holdFiles(chatId, [...picked, ...since.files], [...fromCloud, ...since.cloud]);
        return;
      }
      setFailed(refusal(error));
      putBack?.();
      setImportance((now) => now || level);
      setFiles((now) => [...picked, ...now]);
      setCloud((now) => [...fromCloud, ...now]);
    }).finally(() => { if (mounted.current) setOnTheWay((count) => count - 1); });
  }

  useAskBeforeLeaving(onTheWay > 0);

  // A sticker goes at once, as a message of its own (docs/00 D82); what is being typed stays in the box.
  async function sendSticker(sticker: Sticker) {
    if (inFlight.current || (canSend && !canSend())) return;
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
    if (taking.current) return;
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
        if (event.altKey && event.shiftKey && !mod && event.code === "KeyE" && clips && !sending) {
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
      <CommandList commands={matching} onRun={runCommand} />
      <MentionedStatusNotes html={body.html} nameOf={(userId) => mentionItems?.find((item) => item.id === userId)?.label ?? ""} />
      {mode === "markdown"
        ? <MarkdownEditor ref={editor} label={t("composer.label")} placeholder={t("composer.markdown.placeholder")} initialText={textOf(initialHtml)} autoFocus={autoFocus}
          disabled={sending} onChange={changeBody} />
        : <RichEditor ref={editor} label={t("composer.label")} placeholder={t("composer.placeholder")} initialHtml={initialHtml} disabled={sending} autoFocus={autoFocus}
        mentionItems={mentionItems} showToolbar={expanded} enterSends={!expanded} onChange={changeBody} onSubmit={() => void send()}
        onFiles={attachmentsEnabled ? addFiles : undefined}
        {...shareContact.editorProps} />}
      {shareContact.dialog}
      {attachmentsEnabled && files.length > 0 && <ul className="bc-composer-attachments">{files.map((file, index) => <li key={`${file.name}-${index}`}><PaperClipOutlined aria-hidden="true" /> {file.name}
        {/* Alt text before sending (T-707): "Select More actions on the attachment. Select Add alt text." */}
        {file.type.startsWith("image/") && <button type="button" disabled={sending} onClick={() => setDescribing(file)}
          aria-label={t(altTextOf(file) ? "files.editAltTextOf" : "files.addAltTextOf", { name: file.name })}>{t(altTextOf(file) ? "files.editAltText" : "files.addAltText")}</button>}
        <button type="button" disabled={sending} onClick={() => setFiles((current) => current.filter((_, i) => i !== index))} aria-label={t("composer.removeFile", { name: file.name })}>×</button></li>)}</ul>}
      {describing && <AltTextForm name={describing.name} initial={altTextOf(describing)} onCancel={() => setDescribing(null)}
        onSave={(text) => setAltText(describing, text)} />}
      {attachmentsEnabled && cloud.length > 0 && <ul className="bc-composer-attachments">{cloud.map((file) => <li key={file.fileId}><CloudOutlined aria-hidden="true" /> {file.name}<button type="button" disabled={sending} onClick={() => setCloud((current) => current.filter((x) => x.fileId !== file.fileId))} aria-label={t("composer.removeFile", { name: file.name })}>×</button></li>)}</ul>}
      {showCloud && loadCloudFiles && <CloudFilePicker load={loadCloudFiles} max={Math.max(0, MAX_FILES - files.length - cloud.length)} onClose={() => setShowCloud(false)}
        onPick={(picked) => { setCloud((current) => [...current, ...picked.filter((file) => !current.some((x) => x.fileId === file.fileId))]); setShowCloud(false); }} />}
      {showEmoji && <div className="bc-composer-emoji" role="group" aria-label={t("composer.chooseEmoji")}>{emojis.map((emoji) => <button key={emoji} type="button" disabled={sending} onClick={() => insertEmoji(emoji)} aria-label={t("composer.insertEmoji", { emoji })}>{emoji}</button>)}
        <button type="button" disabled={sending} aria-expanded={allEmoji} onClick={() => setAllEmoji((open) => !open)}>{t("composer.moreEmoji")}</button></div>}
      {showEmoji && allEmoji && <EmojiPicker label={t("composer.chooseEmoji")} custom onClose={() => setAllEmoji(false)} onPick={(emoji) => insertEmoji(emoji)} />}
      {recordingClip && clips && <ClipRecorder video={clipKinds.video} audio={clipKinds.audio} onDone={(file) => addFiles([file])} onClose={() => { setRecordingClip(false); editor.current?.focus(); }} />}
      {showStickers && <StickerPicker disabled={sending} onClose={() => setShowStickers(false)} onPick={(sticker) => void sendSticker(sticker)} />}
      {suggestion && suggestScheduleFor && <div className="bc-composer-suggest" role="note">
        <span>{t("composer.suggestSchedule", { name: suggestScheduleFor.name,
          time: suggestion.toLocaleString(i18n?.language, { weekday: "short", hour: "numeric", minute: "2-digit" }) })}</span>
        <button type="button" onClick={() => { setSendAt(localInputValue(suggestion)); setScheduling(true); }}>{t("composer.suggestScheduleYes")}</button>
        <button type="button" aria-label={t("composer.suggestScheduleNo")} onClick={() => setSuggestionDismissed(true)}>×</button>
      </div>}
      {onTheWay > 0 && <p className="bc-composer-sending" role="status">{t("composer.sending")}</p>}
      {failed && <p className="bc-composer-error" role="alert">{typeof failed === "string" ? `${failed} ${t("composer.draftKept")}` : t("composer.sendFailed")}</p>}
      <div className="bc-composer-footer">
        <div className={`bc-composer-actions${toolsMore ? " is-more" : ""}`}>
          {mode === "rich" && <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("composer.format.toggle")} aria-pressed={expanded} onClick={() => setExpanded((value) => !value)}><FontSizeOutlined aria-hidden="true" /></button>}
          <button className="bc-composer-icon bc-composer-mode bc-narrow-extra" type="button" disabled={sending} onClick={() => setMode(mode === "markdown" ? "rich" : "markdown")}
            aria-label={t(mode === "markdown" ? "composer.markdown.toRich" : "composer.markdown.toMarkdown")}
            aria-pressed={mode === "markdown"} title={t(mode === "markdown" ? "composer.markdown.toRich" : "composer.markdown.toMarkdown")}><CodeOutlined aria-hidden="true" /></button>
          <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseEmoji")} aria-expanded={showEmoji} onClick={() => setShowEmoji((value) => !value)}><SmileOutlined aria-hidden="true" /></button>
          {!onSchedule || !scheduling ? <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("sticker.title")} aria-expanded={showStickers} onClick={() => setShowStickers((value) => !value)}><PictureOutlined aria-hidden="true" /></button> : null}
          {attachmentsEnabled && <><button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseFile")} onClick={() => fileInput.current?.click()}><PaperClipOutlined aria-hidden="true" /></button>
          {clips && <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("clip.title")} title="Alt+Shift+E" aria-expanded={recordingClip}
            onClick={() => setRecordingClip((open) => !open)}><VideoCameraOutlined aria-hidden="true" /></button>}
          {loadCloudFiles && !scheduling && <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("composer.cloudFiles")} aria-expanded={showCloud}
            onClick={() => setShowCloud((open) => !open)}><CloudOutlined aria-hidden="true" /></button>}
          <input ref={fileInput} type="file" multiple className="bc-visually-hidden" aria-label={t("composer.files")} disabled={sending} onChange={(event) => { const chosen = Array.from(event.currentTarget.files ?? []); setFiles((current) => [...current, ...chosen]); event.currentTarget.value = ""; }} /></>}
          {importanceEnabled && <select className={`bc-composer-importance${importance ? "" : " bc-narrow-extra"}`} aria-label={t("composer.importance")} value={importance} disabled={sending}
            onChange={(event) => { const level = Number(event.target.value); setImportance(level); scheduleDraftSave(latest.current.text, level, latest.current.html); }}>
            <option value={0}>{t("composer.standard")}</option>
            <option value={1}>{t("composer.important")}</option>
            {urgentAllowed && <option value={2}>{t("composer.urgent")}</option>}
          </select>}
          {onCreatePoll && <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("poll.new")} onClick={onCreatePoll}><BarChartOutlined aria-hidden="true" /></button>}
          {onPraise && <button className="bc-composer-icon bc-narrow-extra" type="button" disabled={sending} aria-label={t("praise.title")} onClick={onPraise}><TrophyOutlined aria-hidden="true" /></button>}
          {onSchedule && <button className={`bc-composer-icon${scheduling ? "" : " bc-narrow-extra"}`} type="button" disabled={sending} aria-label={t("composer.sendLater")} aria-pressed={scheduling} onClick={() => setScheduling((value) => !value)}><ClockCircleOutlined aria-hidden="true" /></button>}
          {scheduling && <input className="bc-composer-importance" type="datetime-local" aria-label={t("composer.sendAt")} value={sendAt} disabled={sending} onChange={(event) => setSendAt(event.target.value)} />}
          <button className="bc-composer-icon bc-narrow-more" type="button" aria-label={t("composer.moreTools")} aria-expanded={toolsMore} onClick={() => setToolsMore((open) => !open)}><PlusOutlined aria-hidden="true" /></button>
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

/** A time as a datetime-local field's value, in this computer's time zone. */
export function localInputValue(when: Date): string {
  const pad = (value: number) => String(value).padStart(2, "0");
  return `${when.getFullYear()}-${pad(when.getMonth() + 1)}-${pad(when.getDate())}T${pad(when.getHours())}:${pad(when.getMinutes())}`;
}

/** The server's reason for refusing a message (a 4xx with a title), or true when it simply failed. */
function refusal(error: unknown): boolean | string {
  return error instanceof ApiError && error.status >= 400 && error.status < 500 && error.title ? error.title : true;
}
