import { useState } from "react";
import { useTranslation } from "react-i18next";

/** Microsoft: "You can forward up to five messages at a time" (the server enforces the same limit). */
export const MAX_FORWARD = 5;

export function ForwardBar({ count, targets, onSend, onCancel, label }: {
  count: number;
  /** In place of "n of 5 messages": what goes (one image, T-542). */
  label?: string;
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
  const [failed, setFailed] = useState(false);
  const send = async () => {
    setBusy(true);
    setFailed(false);
    try { await onSend(target, note.trim()); } catch { setFailed(true); } finally { setBusy(false); }
  };
  return (
    <div className="bc-chat-replying bc-forward-bar" role="group" aria-label={t("chat.forward")}>
      <span>{label ?? t("chat.forwardCount", { count, max: MAX_FORWARD })}</span>
      <select aria-label={t("chat.forwardTo")} value={target} onChange={(event) => setChosen(event.target.value)}>
        {targets.map((item) => <option key={item.id} value={item.id}>{item.title}</option>)}
      </select>
      <input aria-label={t("chat.forwardNote")} placeholder={t("chat.forwardNote")} value={note} maxLength={2000} onChange={(event) => setNote(event.target.value)} />
      <button type="button" className="bc-chat-action" disabled={busy || count === 0 || !target} onClick={() => void send()}>{t("chat.forwardSend")}</button>
      <button type="button" className="bc-chat-action" onClick={onCancel}>{t("chat.cancel")}</button>
      {failed && <span role="alert" className="bc-composer-error">{t("chat.forwardFailed")}</span>}
    </div>
  );
}
