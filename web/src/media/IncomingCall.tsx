import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../store/session";
import { startRing } from "./ringtone";

const QUICK_REPLIES = ["call.replyLater", "call.replyBusy", "call.replyText"] as const;

/** An incoming call (T-132): who calls, answer with or without video, decline, or decline with a message. Rings while shown. */
export function IncomingCall({ callerName, video, scamSuspected = false, onAccept, onDecline, onReply }: {
  callerName: string; video: boolean; onAccept: (video: boolean) => void; onDecline: () => void; onReply: (text: string) => void;
  /** Someone of another organisation whose chat request looked like impersonation (T-330): "scam suspected". */
  scamSuspected?: boolean;
}) {
  const { t } = useTranslation();
  const [replying, setReplying] = useState(false);
  const [text, setText] = useState("");
  const ringtone = useSession((state) => state.settings.ringtone ?? "classic");
  useEffect(() => startRing(ringtone), [ringtone]);
  return (
    <div className="bc-call-incoming" role="alertdialog" aria-labelledby="bc-call-incoming-title">
      <p id="bc-call-incoming-title">{t(video ? "call.incomingVideo" : "call.incomingAudio", { name: callerName })}</p>
      {scamSuspected && <p className="bc-call-scam"><strong>{t("call.scamSuspected")}</strong> {t("call.scamHint", { name: callerName })}</p>}
      <div className="bc-call-incoming-actions">
        {video && <button type="button" className="bc-call-accept" onClick={() => onAccept(true)}>{t("call.acceptVideo")}</button>}
        <button type="button" className="bc-call-accept" onClick={() => onAccept(false)}>{t("call.acceptAudio")}</button>
        <button type="button" className="bc-call-decline" onClick={onDecline}>{t("call.decline")}</button>
        <button type="button" className="bc-call-reply" aria-expanded={replying} onClick={() => setReplying((open) => !open)}>{t("call.reply")}</button>
      </div>
      {replying && (
        <div className="bc-call-replies">
          {QUICK_REPLIES.map((key) => <button key={key} type="button" onClick={() => onReply(t(key))}>{t(key)}</button>)}
          <form onSubmit={(event) => { event.preventDefault(); if (text.trim()) onReply(text.trim()); }}>
            <input aria-label={t("call.replyOwn")} placeholder={t("call.replyOwn")} value={text} maxLength={500} onChange={(event) => setText(event.target.value)} />
            <button type="submit" disabled={!text.trim()}>{t("call.replySend")}</button>
          </form>
        </div>
      )}
    </div>
  );
}
