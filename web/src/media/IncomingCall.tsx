import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { startRing } from "./ringtone";

/** An incoming call (T-132): who calls, answer with or without video, or decline. Rings while shown. */
export function IncomingCall({ callerName, video, onAccept, onDecline }: {
  callerName: string; video: boolean; onAccept: (video: boolean) => void; onDecline: () => void;
}) {
  const { t } = useTranslation();
  useEffect(() => startRing(), []);
  return (
    <div className="bc-call-incoming" role="alertdialog" aria-labelledby="bc-call-incoming-title">
      <p id="bc-call-incoming-title">{t(video ? "call.incomingVideo" : "call.incomingAudio", { name: callerName })}</p>
      <div className="bc-call-incoming-actions">
        {video && <button type="button" className="bc-call-accept" onClick={() => onAccept(true)}>{t("call.acceptVideo")}</button>}
        <button type="button" className="bc-call-accept" onClick={() => onAccept(false)}>{t("call.acceptAudio")}</button>
        <button type="button" className="bc-call-decline" onClick={onDecline}>{t("call.decline")}</button>
      </div>
    </div>
  );
}
