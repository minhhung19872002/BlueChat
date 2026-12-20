import { Modal } from "antd";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, type CallInfo } from "../api/calls";

/**
 * Explicit recording consent (T-768; Microsoft Learn "Manage participant agreement for recording and transcription", updated 2026-05-11):
 * "When a participant decides to un-mute, turn on their camera, or share content, they're asked to respond 'Yes' or 'No' to consent to be
 * included in the meeting recording and transcription." Yes gives the mic, camera and sharing back and does what was asked once the room
 * allows it; "If a participant responds 'No' to the question, they have a view-only meeting experience" (asked again next time).
 */
export function useRecordingConsent(call: CallInfo | undefined, me: string | undefined, permissions: number) {
  const { t } = useTranslation();
  const mine = call?.participants.find((p) => p.userId === me);
  const needed = call?.consentRequired === true && mine?.consentNeeded === true;
  const [asking, setAsking] = useState<(() => void) | null>(null);
  const pending = useRef<(() => void) | null>(null);
  useEffect(() => {
    if (!needed && pending.current) {
      const action = pending.current;
      pending.current = null;
      action();
    }
  }, [needed, permissions]);
  const answer = (consent: boolean) => {
    const action = asking;
    setAsking(null);
    if (!call) return;
    if (consent) pending.current = action;
    void callsApi.recordingConsent(call.id, consent).catch(() => { pending.current = null; });
  };
  /** Does `action` now, or after the person agreed to be recorded. */
  const ask = (action: () => void) => { if (needed) setAsking(() => action); else action(); };
  const prompt: ReactNode = <Modal open={asking !== null} title={t("call.recordConsentTitle")} onCancel={() => answer(false)}
    okText={t("call.recordConsentYes")} cancelText={t("call.recordConsentNo")} onOk={() => answer(true)}>
    <p>{t("call.recordConsentText")}</p>
  </Modal>;
  return { needed, ask, prompt };
}
