import { useState } from "react";
import { useTranslation } from "react-i18next";

export interface ScheduledView {
  id: string;
  text: string;
  when: string;
  /** ISO time it is due. */
  sendAt: string;
  failed: boolean;
}

/** Value for a datetime-local input in the browser's own time zone. */
export function toLocalInput(iso: string): string {
  const date = new Date(iso);
  const pad = (value: number) => String(value).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

/** The user's pending scheduled messages in this chat: change the text or the time, or cancel. */
export function ScheduledList({ items, onCancel, onUpdate }: {
  items: ScheduledView[];
  onCancel?: (id: string) => void | Promise<void>;
  onUpdate?: (id: string, text: string, sendAt: Date) => Promise<void>;
}) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState<string | null>(null);
  const [text, setText] = useState("");
  const [sendAt, setSendAt] = useState("");
  const [error, setError] = useState(false);
  const start = (item: ScheduledView) => {
    setEditing(item.id);
    setText(item.text);
    setSendAt(toLocalInput(item.sendAt));
    setError(false);
  };
  const save = async (id: string) => {
    const when = new Date(sendAt);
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
          <input aria-label={t("chat.scheduledText")} value={text} maxLength={28000} onChange={(event) => setText(event.target.value)} />
          <input type="datetime-local" aria-label={t("composer.sendAt")} value={sendAt} onChange={(event) => setSendAt(event.target.value)} />
          <button type="button" className="bc-chat-action" onClick={() => void save(item.id)}>{t("chat.save")}</button>
          <button type="button" className="bc-chat-action" onClick={() => setEditing(null)}>{t("chat.cancel")}</button>
          {error && <span role="alert" className="bc-composer-error">{t("chat.scheduledInvalid")}</span>}
        </> : <>
          <span>{t(item.failed ? "chat.scheduledFailed" : "chat.scheduledFor", { when: item.when })}</span> <q>{item.text}</q>
          {onUpdate && !item.failed && <button type="button" className="bc-chat-action" onClick={() => start(item)}>{t("chat.editScheduled")}</button>}
          {onCancel && <button type="button" className="bc-chat-action" onClick={() => void onCancel(item.id)}>{t("chat.cancelScheduled")}</button>}
        </>}
      </li>)}
    </ul>
  );
}
