import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";

/** Microsoft: "You can forward up to five messages at a time" (the server enforces the same limit). */
export const MAX_FORWARD = 5;

/** Files one message carries (the server's limit). */
const MAX_FILES = 10;

export function ForwardBar({ count, targets, onSend, onCancel, label, files = 0 }: {
  count: number;
  /** In place of "n of 5 messages": what goes (one image, T-542). */
  label?: string;
  /** How many attached files go with what is chosen (T-1011). */
  files?: number;
  targets: { id: string; title: string }[];
  onSend: (targetConversationId: string, note: string) => Promise<void>;
  onCancel: () => void;
}) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState(targets[0]?.id ?? "");
  // If the chosen chat stops being a target (the person left it), fall back to the first one still there.
  const target = targets.some((item) => item.id === chosen) ? chosen : targets[0]?.id ?? "";
  const [note, setNote] = useState("");
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const send = async () => {
    setBusy(true);
    setFailed(null);
    try { await onSend(target, note.trim()); } catch (error) { setFailed(error instanceof ApiError && error.title ? error.title : t("chat.forwardFailed")); } finally { setBusy(false); }
  };
  return (
    <div className="bc-chat-replying bc-forward-bar" role="group" aria-label={t("chat.forward")}>
      <span>{label ?? t("chat.forwardCount", { count, max: MAX_FORWARD })}</span>
      <select aria-label={t("chat.forwardTo")} value={target} onChange={(event) => setChosen(event.target.value)}>
        {targets.map((item) => <option key={item.id} value={item.id}>{item.title}</option>)}
      </select>
      <input aria-label={t("chat.forwardNote")} placeholder={t("chat.forwardNote")} value={note} maxLength={2000} onChange={(event) => setNote(event.target.value)} />
      <button type="button" className="bc-chat-action" disabled={busy || count === 0 || !target || files > MAX_FILES} onClick={() => void send()}>{t("chat.forwardSend")}</button>
      <button type="button" className="bc-chat-action" onClick={onCancel}>{t("chat.cancel")}</button>
      {files > 0 && <small className="bc-forward-files" role={files > MAX_FILES ? "alert" : undefined}>{files > MAX_FILES
        ? t("chat.forwardTooManyFiles", { max: MAX_FILES }) : t("chat.forwardFiles", { count: files })}</small>}
      {failed && <span role="alert" className="bc-composer-error">{failed}</span>}
    </div>
  );
}
