import { useState } from "react";
import { useTranslation } from "react-i18next";

export interface ScheduledView {
  id: string;
  text: string;
  when: string;
  /** ISO time it is due. */
  sendAt: string;
  failed: boolean;
  /** Why it was not sent. */
  reason?: string | null;
}

/** Same limit as the server's message text. */
const MAX_TEXT = 20_000;

/** Value for a datetime-local input in the browser's own time zone. */
export function toLocalInput(iso: string): string {
  const date = new Date(iso);
  const pad = (value: number) => String(value).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

/** A new time offered for a message that was not sent: its own time has passed. */
const AGAIN_MS = 10 * 60_000;

/** The user's scheduled messages in this chat that wait or were not sent: change the text or the time (one not sent waits again), or delete. */
export function ScheduledList({ items, onCancel, onUpdate }: {
  items: ScheduledView[];
  onCancel?: (id: string) => void | Promise<void>;
  onUpdate?: (id: string, text: string, sendAt: Date) => Promise<void>;
}) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState<string | null>(null);
  const [text, setText] = useState("");
  const [sendAt, setSendAt] = useState("");
  // The field shows minutes only; unless the person changes it, the exact original time is kept.
  const [original, setOriginal] = useState({ local: "", iso: "" });
  const [error, setError] = useState(false);
  const start = (item: ScheduledView) => {
    setEditing(item.id);
    setText(item.text);
    const at = item.failed ? new Date(Date.now() + AGAIN_MS).toISOString() : item.sendAt;
    setSendAt(toLocalInput(at));
    setOriginal({ local: toLocalInput(at), iso: at });
    setError(false);
  };
  const save = async (id: string) => {
    const when = new Date(sendAt === original.local ? original.iso : sendAt);
    if (!text.trim() || Number.isNaN(when.getTime()) || when.getTime() <= Date.now() || !onUpdate) {
      setError(true);
      return;
    }

    try {
      await onUpdate(id, text.trim(), when);
      setEditing(null);
    } catch {
      setError(true);
    }
  };
  return (
    <ul className="bc-chat-scheduled" aria-label={t("chat.scheduled")}>
      {items.map((item) => <li key={item.id} className={item.failed ? "is-failed" : undefined}>
        {editing === item.id ? <>
          {/* A textarea keeps line breaks, which an input would drop. */}
          <textarea aria-label={t("chat.scheduledText")} value={text} maxLength={MAX_TEXT} rows={3} onChange={(event) => setText(event.target.value)} />
          <input type="datetime-local" aria-label={t("composer.sendAt")} value={sendAt} onChange={(event) => setSendAt(event.target.value)} />
          <button type="button" className="bc-chat-action" onClick={() => void save(item.id)}>{t("chat.save")}</button>
          <button type="button" className="bc-chat-action" onClick={() => setEditing(null)}>{t("chat.cancel")}</button>
          {error && <span role="alert" className="bc-composer-error">{t("chat.scheduledInvalid")}</span>}
        </> : <>
          <span>{t(item.failed ? "chat.scheduledFailed" : "chat.scheduledFor", { when: item.when })}</span> <q>{item.text}</q>
          {item.failed && item.reason && <small>{item.reason}</small>}
          {onUpdate && <button type="button" className="bc-chat-action" onClick={() => start(item)}>{t(item.failed ? "chat.scheduleAgain" : "chat.editScheduled")}</button>}
          {onCancel && <button type="button" className="bc-chat-action" onClick={() => void onCancel(item.id)}>{t(item.failed ? "chat.deleteScheduled" : "chat.cancelScheduled")}</button>}
        </>}
      </li>)}
    </ul>
  );
}
