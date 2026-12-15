import { CloseOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { MAX_RTT_TEXT, type CallParticipant, type RttLine } from "./callConnection";

/** After this long without a keystroke, what I typed becomes a message in the feed. */
export const RTT_IDLE_MS = 1500;

/**
 * Real-time text beside the call (T-639; Microsoft Support "Real-Time Text (RTT) In Microsoft Teams", read 2026-12-15: text "transmitted
 * instantly, character by character as it's typed, without needing to press send"; "When you stop typing, your message will become part
 * of the feed"). Others' text shows as they type it; mine goes out on every keystroke.
 */
export function RttPanel({ feed, drafts, participants, selfId, canType, onType, onClose }: {
  feed: RttLine[]; drafts: Record<string, string>; participants: CallParticipant[]; selfId: string; canType: boolean;
  onType: (text: string, done: boolean) => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const idle = useRef<number | undefined>(undefined);
  const nameOf = (id: string) => id === selfId ? t("call.rttYou") : participants.find((p) => p.id === id)?.name || t("call.rttSomeone");
  const finish = (value: string) => {
    window.clearTimeout(idle.current);
    if (value) onType(value, true);
    setText("");
  };
  useEffect(() => () => window.clearTimeout(idle.current), []);
  const change = (value: string) => {
    const whole = value.slice(0, MAX_RTT_TEXT);
    setText(whole);
    onType(whole, false);
    window.clearTimeout(idle.current);
    idle.current = window.setTimeout(() => finish(whole), RTT_IDLE_MS);
  };
  const typing = Object.entries(drafts).filter(([, draft]) => draft);
  return <aside className="bc-call-chat bc-call-rtt" aria-label={t("call.rtt")}>
    <header><h2>{t("call.rtt")}</h2>
      <button type="button" aria-label={t("call.rttClose")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    <ol className="bc-call-rtt-feed" aria-live="polite">
      {feed.map((line, index) => <li key={index}><strong>{nameOf(line.participant)}</strong> {line.text}</li>)}
    </ol>
    {typing.length > 0 && <ul className="bc-call-rtt-typing" aria-live="polite">
      {typing.map(([id, draft]) => <li key={id}><strong>{t("call.rttTyping", { name: nameOf(id) })}</strong> {draft}</li>)}
    </ul>}
    {canType && <textarea aria-label={t("call.rttType")} placeholder={t("call.rttType")} value={text} maxLength={MAX_RTT_TEXT}
      onChange={(event) => change(event.target.value)}
      onKeyDown={(event) => { if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); finish(text); } }} />}
  </aside>;
}
