import { Checkbox, Input, Modal, Select } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { presenceApi } from "../api/presence";
import { toLocalInput } from "../modules/chat/ScheduledList";
import { rememberPresence } from "./presenceStore";

const CLEAR_AFTER = ["never", "1h", "4h", "today", "week", "custom"] as const;
/** "keep": the time the message that is set already has. */
type ClearAfter = (typeof CLEAR_AFTER)[number] | "keep";

function until(choice: ClearAfter): string | null {
  const now = new Date();
  if (choice === "1h") return new Date(now.getTime() + 3_600_000).toISOString();
  if (choice === "4h") return new Date(now.getTime() + 4 * 3_600_000).toISOString();
  if (choice === "today") { const end = new Date(now); end.setHours(23, 59, 59, 0); return end.toISOString(); }
  if (choice === "week") return new Date(now.getTime() + 7 * 86_400_000).toISOString();
  return null;
}

/** "Set status message": text up to 280 characters, "Show when people message me", "Clear status message after". A message that is set is
 * there to be changed, with its own time (BUG-242). */
export function StatusMessageDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const [message, setMessage] = useState("");
  const [show, setShow] = useState(false);
  const [clearAfter, setClearAfter] = useState<ClearAfter>("today");
  const [custom, setCustom] = useState(() => toLocalInput(new Date(Date.now() + 86_400_000).toISOString()));
  const [current, setCurrent] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // What the person already changed is not replaced by the answer that comes after it.
  const touched = useRef(false);
  useEffect(() => {
    if (!open) return;
    let closed = false;
    presenceApi.me().then((mine) => {
      if (closed || touched.current || !mine.presence.message) return;
      setMessage(mine.presence.message);
      setShow(mine.presence.showMessageWhenMessaging);
      setCurrent(mine.messageUntil);
      setClearAfter(mine.messageUntil ? "keep" : "never");
    }).catch(() => undefined);
    return () => { closed = true; };
  }, [open]);
  const save = async (text: string | null) => {
    const chosen = clearAfter === "keep" ? current : clearAfter === "custom" ? custom : null;
    const end = chosen ? new Date(chosen) : null;
    if (text && (clearAfter === "custom" || clearAfter === "keep") && !(end && end.getTime() > Date.now())) { setError(t("presence.untilInvalid")); return; }
    setBusy(true);
    setError(null);
    try { rememberPresence((await presenceApi.setMessage(text, text ? end?.toISOString() ?? until(clearAfter) : null, show)).presence); onClose(); }
    catch { setError(t("presence.messageFailed")); } finally { setBusy(false); }
  };
  return <Modal open={open} title={t("presence.setMessage")} onCancel={onClose} okText={t("presence.done")} cancelText={t("presence.clearMessage")}
    confirmLoading={busy} onOk={() => void save(message.trim() || null)} cancelButtonProps={{ onClick: () => void save(null) }}>
    <Input.TextArea aria-label={t("presence.messageLabel")} value={message} maxLength={280} showCount autoSize={{ minRows: 2, maxRows: 5 }}
      onChange={(event) => { touched.current = true; setMessage(event.target.value); }} />
    <div className="bc-presence-show"><Checkbox checked={show} onChange={(event) => { touched.current = true; setShow(event.target.checked); }}>{t("presence.showWhenMessaging")}</Checkbox></div>
    <label className="bc-presence-clear">{t("presence.clearAfter")}
      <Select value={clearAfter} onChange={(value) => { touched.current = true; setClearAfter(value); }} options={[
        ...(current ? [{ value: "keep" as const, label: new Intl.DateTimeFormat(i18n.language, { dateStyle: "short", timeStyle: "short" }).format(new Date(current)) }] : []),
        ...CLEAR_AFTER.map((value) => ({ value, label: t(`presence.clear.${value}`) }))]} />
    </label>
    {clearAfter === "custom" && <input type="datetime-local" className="bc-presence-custom" aria-label={t("presence.clearAt")} value={custom} onChange={(event) => setCustom(event.target.value)} />}
    {error && <p role="alert">{error}</p>}
  </Modal>;
}
