import { useState } from "react";
import { useTranslation } from "react-i18next";
import { WarningOutlined } from "@ant-design/icons";

/**
 * The answer bar of a chat someone of another organisation started (T-239). When the request may be someone posing as this
 * organisation or one of its people (T-330), it warns of high risk and accepting asks once more, after the messages were read.
 */
export function ExternalRequestBar({ state, name, risk, colleague, onAnswer, onBlockAndReport, onDelete }: {
  state: "pending" | "blocked"; name: string; risk: boolean; onAnswer: (blocked: boolean) => void;
  /** A first chat from someone in my organisation (T-743): "the sender will not be notified that you blocked them". */
  colleague?: boolean;
  /** A group chat someone outside the organisation added me to (T-744): "Select Accept or Delete"; Delete leaves it and removes it for me. */
  onDelete?: () => void;
  /** At risk: block and send their latest message to the organisation's reports (T-330). */
  onBlockAndReport?: () => Promise<void>;
}) {
  const { t } = useTranslation();
  const [confirming, setConfirming] = useState(false);
  if (state === "pending" && onDelete) {
    // "Deleting shows a pop-up window with the option to "Block and Report" the person" (T-844; Microsoft Support "Accept, block, or delete
    // chat or meeting requests from people outside your organization in Microsoft Teams", read 2026-12-21).
    if (confirming) {
      return <div className="bc-chat-readonly bc-chat-request" role="alertdialog" aria-label={t("chat.externalRequest.deleteTitle")}>
        <p>{t("chat.externalRequest.deleteConfirm")}</p>
        <button type="button" className="bc-primary" onClick={onDelete}>{t("chat.externalRequest.delete")}</button>
        {onBlockAndReport && <button type="button" onClick={() => void onBlockAndReport()}>{t("chat.externalRequest.blockReport")}</button>}
        <button type="button" onClick={() => setConfirming(false)}>{t("chat.externalRequest.cancel")}</button>
      </div>;
    }
    return <div className="bc-chat-readonly bc-chat-request" role="group" aria-label={t("chat.externalRequest.label")}>
      <p>{t("chat.externalRequest.pendingGroup", { name })}</p>
      <button type="button" className="bc-primary" onClick={() => onAnswer(false)}>{t("chat.externalRequest.accept")}</button>
      <button type="button" onClick={() => setConfirming(true)}>{t("chat.externalRequest.delete")}</button>
    </div>;
  }
  if (state === "blocked") {
    return <div className="bc-chat-readonly bc-chat-request" role="group" aria-label={t("chat.externalRequest.label")}>
      <p>{t("chat.externalRequest.blocked", { name })}</p>
      <button type="button" onClick={() => onAnswer(false)}>{t("chat.externalRequest.unblock")}</button>
    </div>;
  }
  return <div className={`bc-chat-readonly bc-chat-request${risk ? " bc-chat-request-risk" : ""}`} role="group" aria-label={t("chat.externalRequest.label")}>
    {risk && <p className="bc-chat-request-warning" role="alert"><WarningOutlined aria-hidden /> {t("chat.externalRequest.risk", { name })}</p>}
    <p>{t(confirming ? "chat.externalRequest.confirm" : colleague ? "chat.externalRequest.pendingColleague" : "chat.externalRequest.pending", { name })}</p>
    {confirming
      ? <button type="button" className="bc-chat-request-anyway" onClick={() => onAnswer(false)}>{t("chat.externalRequest.acceptAnyway")}</button>
      : <button type="button" className={risk ? undefined : "bc-primary"} onClick={() => (risk ? setConfirming(true) : onAnswer(false))}>{t("chat.externalRequest.accept")}</button>}
    {risk && onBlockAndReport
      ? <button type="button" className="bc-primary" onClick={() => void onBlockAndReport()}>{t("chat.externalRequest.blockReport")}</button>
      : <button type="button" className={risk ? "bc-primary" : undefined} onClick={() => onAnswer(true)}>{t("chat.externalRequest.block")}</button>}
  </div>;
}
