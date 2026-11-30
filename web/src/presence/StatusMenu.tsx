import { Checkbox, Input, Modal, Select } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Availability, presenceApi } from "../api/presence";
import { availabilityName } from "./PresenceDot";
import { rememberPresence } from "./presenceStore";

/** The statuses a person sets (Microsoft: Available, Busy, Do not disturb, Be right back, Appear away, Appear offline). */
export const SETTABLE = [Availability.Available, Availability.Busy, Availability.DoNotDisturb, Availability.BeRightBack, Availability.Away, Availability.Offline];

export async function chooseStatus(status: number | null) {
  rememberPresence((await presenceApi.setStatus(status)).presence);
}

const CLEAR_AFTER = ["never", "1h", "4h", "today", "week"] as const;

function until(choice: (typeof CLEAR_AFTER)[number]): string | null {
  const now = new Date();
  if (choice === "1h") return new Date(now.getTime() + 3_600_000).toISOString();
  if (choice === "4h") return new Date(now.getTime() + 4 * 3_600_000).toISOString();
  if (choice === "today") { const end = new Date(now); end.setHours(23, 59, 59, 0); return end.toISOString(); }
  if (choice === "week") return new Date(now.getTime() + 7 * 86_400_000).toISOString();
  return null;
}

/** "Set status message": text up to 280 characters, "Show when people message me", "Clear status message after". */
export function StatusMessageDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const [message, setMessage] = useState("");
  const [show, setShow] = useState(false);
  const [clearAfter, setClearAfter] = useState<(typeof CLEAR_AFTER)[number]>("today");
  const [busy, setBusy] = useState(false);
  const save = async (text: string | null) => {
    setBusy(true);
    try { rememberPresence((await presenceApi.setMessage(text, text ? until(clearAfter) : null, show)).presence); onClose(); } finally { setBusy(false); }
  };
  return <Modal open={open} title={t("presence.setMessage")} onCancel={onClose} okText={t("presence.done")} cancelText={t("presence.clearMessage")}
    confirmLoading={busy} onOk={() => void save(message.trim() || null)} cancelButtonProps={{ onClick: () => void save(null) }}>
    <Input.TextArea aria-label={t("presence.messageLabel")} value={message} maxLength={280} showCount autoSize={{ minRows: 2, maxRows: 5 }}
      onChange={(event) => setMessage(event.target.value)} />
    <Checkbox checked={show} onChange={(event) => setShow(event.target.checked)}>{t("presence.showWhenMessaging")}</Checkbox>
    <label className="bc-presence-clear">{t("presence.clearAfter")}
      <Select value={clearAfter} onChange={setClearAfter} options={CLEAR_AFTER.map((value) => ({ value, label: t(`presence.clear.${value}`) }))} />
    </label>
  </Modal>;
}

export const statusLabelKey = (status: number) => status === Availability.Away ? "presence.appearAway"
  : status === Availability.Offline ? "presence.appearOffline" : `presence.${availabilityName(status)}`;
