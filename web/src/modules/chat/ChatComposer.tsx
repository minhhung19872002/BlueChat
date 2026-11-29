import { ClockCircleOutlined, PaperClipOutlined, SendOutlined, SmileOutlined } from "@ant-design/icons";
import { useEffect, useId, useRef, useState, type FormEvent, type KeyboardEvent } from "react";
import { useTranslation } from "react-i18next";
import "./ChatComposer.css";

export interface ComposedMessage {
  text: string;
  files: File[];
  /** 0 standard, 1 important, 2 urgent (server numbering). */
  importance: number;
}

interface ChatComposerProps {
  onSend: (message: ComposedMessage) => void | Promise<void>;
  onTyping?: () => void | Promise<void>;
  hint?: string;
  attachmentsEnabled?: boolean;
  /** Text and importance restored from the saved draft of this chat. */
  initialText?: string;
  initialImportance?: number;
  /** Called a moment after typing stops, so the draft can be saved for the user's other devices. */
  onDraftChange?: (text: string, importance: number) => void;
  /** Offer the importance choice (standard, important, urgent). */
  importanceEnabled?: boolean;
  /** Offer "send later": the message goes to this callback with the chosen time instead of onSend. */
  onSchedule?: (message: ComposedMessage, sendAt: Date) => void | Promise<void>;
}

const DRAFT_SAVE_DELAY_MS = 800;

const emojis = ["😀", "😊", "👍", "❤️", "🎉", "👀"];

/** Reusable composer. The caller owns delivery; a failed delivery leaves the draft intact. */
export function ChatComposer({ onSend, onTyping, hint, attachmentsEnabled = true, initialText = "", initialImportance = 0, onDraftChange, importanceEnabled = false, onSchedule }: ChatComposerProps) {
  const { t } = useTranslation();
  const draftId = useId();
  const [draft, setDraft] = useState(initialText);
  const [importance, setImportance] = useState(initialImportance);
  const [scheduling, setScheduling] = useState(false);
  const [sendAt, setSendAt] = useState("");
  const draftTimer = useRef<number>();
  const [files, setFiles] = useState<File[]>([]);
  const [showEmoji, setShowEmoji] = useState(false);
  const [sending, setSending] = useState(false);
  const [failed, setFailed] = useState(false);
  const inFlight = useRef(false);
  const lastTypingAt = useRef(0);
  const fileInput = useRef<HTMLInputElement>(null);
  const draftInput = useRef<HTMLTextAreaElement>(null);

  useEffect(() => () => { if (draftTimer.current) window.clearTimeout(draftTimer.current); }, []);

  function scheduleDraftSave(text: string, level: number) {
    if (!onDraftChange) return;
    if (draftTimer.current) window.clearTimeout(draftTimer.current);
    draftTimer.current = window.setTimeout(() => onDraftChange(text, level), DRAFT_SAVE_DELAY_MS);
  }

  async function send() {
    const text = draft.trim();
    if (inFlight.current || (!text && (!attachmentsEnabled || files.length === 0))) return;
    inFlight.current = true;
    setSending(true);
    setFailed(false);
    try {
      if (draftTimer.current) window.clearTimeout(draftTimer.current);
      if (scheduling && onSchedule) {
        const when = new Date(sendAt);
        if (!sendAt || Number.isNaN(when.getTime()) || when.getTime() <= Date.now()) throw new Error("send_at_invalid");
        await onSchedule({ text, files, importance }, when);
        setScheduling(false);
        setSendAt("");
      } else {
        await onSend({ text, files, importance });
      }
      setDraft("");
      setImportance(0);
      setFiles([]);
      setShowEmoji(false);
    } catch {
      setFailed(true);
    } finally {
      inFlight.current = false;
      setSending(false);
    }
  }

  function submit(event: FormEvent) { event.preventDefault(); void send(); }
  function handleKeyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (!event.nativeEvent.isComposing && (event.ctrlKey || event.metaKey) && event.key === "Enter") {
      event.preventDefault();
      void send();
    }
  }
  function insertEmoji(emoji: string) {
    const field = draftInput.current;
    const start = field?.selectionStart ?? draft.length;
    const end = field?.selectionEnd ?? start;
    setDraft((current) => current.slice(0, start) + emoji + current.slice(end));
    setShowEmoji(false);
    requestAnimationFrame(() => { field?.focus(); field?.setSelectionRange(start + emoji.length, start + emoji.length); });
  }

  function changeDraft(value: string) {
    setDraft(value);
    scheduleDraftSave(value, importance);
    const now = Date.now();
    if (!value.trim() || !onTyping || now - lastTypingAt.current < 2_000) return;
    lastTypingAt.current = now;
    void Promise.resolve(onTyping()).catch(() => undefined);
  }

  return (
    <form className="bc-composer" onSubmit={submit} aria-label={t("composer.label")}>
      <label className="bc-visually-hidden" htmlFor={draftId}>{t("composer.label")}</label>
      <textarea id={draftId} ref={draftInput} value={draft} disabled={sending} onChange={(event) => changeDraft(event.target.value)} onKeyDown={handleKeyDown} placeholder={t("composer.placeholder")} rows={2} />
      {attachmentsEnabled && files.length > 0 && <ul className="bc-composer-attachments">{files.map((file, index) => <li key={`${file.name}-${index}`}><PaperClipOutlined aria-hidden="true" /> {file.name}<button type="button" disabled={sending} onClick={() => setFiles((current) => current.filter((_, i) => i !== index))} aria-label={t("composer.removeFile", { name: file.name })}>×</button></li>)}</ul>}
      {showEmoji && <div className="bc-composer-emoji" role="group" aria-label={t("composer.chooseEmoji")}>{emojis.map((emoji) => <button key={emoji} type="button" disabled={sending} onClick={() => insertEmoji(emoji)} aria-label={t("composer.insertEmoji", { emoji })}>{emoji}</button>)}</div>}
      {failed && <p className="bc-composer-error" role="alert">{t("composer.sendFailed")}</p>}
      <div className="bc-composer-footer">
        <div className="bc-composer-actions">
          <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseEmoji")} aria-expanded={showEmoji} onClick={() => setShowEmoji((value) => !value)}><SmileOutlined aria-hidden="true" /></button>
          {attachmentsEnabled && <><button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.chooseFile")} onClick={() => fileInput.current?.click()}><PaperClipOutlined aria-hidden="true" /></button>
          <input ref={fileInput} type="file" multiple className="bc-visually-hidden" aria-label={t("composer.files")} disabled={sending} onChange={(event) => { const chosen = Array.from(event.currentTarget.files ?? []); setFiles((current) => [...current, ...chosen]); event.currentTarget.value = ""; }} /></>}
          {importanceEnabled && <select className="bc-composer-importance" aria-label={t("composer.importance")} value={importance} disabled={sending}
            onChange={(event) => { const level = Number(event.target.value); setImportance(level); scheduleDraftSave(draft, level); }}>
            <option value={0}>{t("composer.standard")}</option>
            <option value={1}>{t("composer.important")}</option>
            <option value={2}>{t("composer.urgent")}</option>
          </select>}
          {onSchedule && <button className="bc-composer-icon" type="button" disabled={sending} aria-label={t("composer.sendLater")} aria-pressed={scheduling} onClick={() => setScheduling((value) => !value)}><ClockCircleOutlined aria-hidden="true" /></button>}
          {scheduling && <input className="bc-composer-importance" type="datetime-local" aria-label={t("composer.sendAt")} value={sendAt} disabled={sending} onChange={(event) => setSendAt(event.target.value)} />}
          {hint && <span>{hint}</span>}
        </div>
        <button className="bc-composer-send" type="submit" disabled={sending || (!draft.trim() && (!attachmentsEnabled || files.length === 0))}><SendOutlined aria-hidden="true" /> {t(scheduling ? "composer.schedule" : "composer.send")}</button>
      </div>
    </form>
  );
}
