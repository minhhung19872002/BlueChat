import { DislikeOutlined, LikeOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { callsApi } from "../api/calls";

/** One call in ten asks (T-803; Microsoft Learn "Use CQD to manage call and meeting quality in Microsoft Teams": Rate My Call
 * "automatically pops up after one in every 10 calls, or 10 percent"). */
export const CALL_SURVEY_ONE_IN = 10;

/** Whether this person may be asked: their calling policy's ReceiveSurveysMode, and with EnabledUserOverride their own setting. */
export function surveysOn(mode: string | undefined, setting: boolean | undefined): boolean {
  return mode !== "Disabled" && (mode !== "EnabledUserOverride" || setting !== false);
}

/**
 * "Rate My Call" after a call (T-803): "a simple 'Thumbs Up' or 'Thumbs Down' evaluation of call quality" (sent as 5 or 1), with optional
 * feedback in my own words; dismissing it sends nothing.
 */
export function CallSurvey({ callId, onDone, send: sendRating = callsApi.rate }: { callId: string; onDone: () => void;
  /** How the answer is sent: a guest without an account sends it with their pass (T-804). */
  send?: (callId: string, rating: 1 | 5, comment: string | null) => Promise<unknown> }) {
  const { t } = useTranslation();
  const [rating, setRating] = useState<1 | 5 | null>(null);
  const [comment, setComment] = useState("");
  const send = () => {
    if (rating === null) return;
    void sendRating(callId, rating, comment.trim() || null).catch(() => undefined);
    onDone();
  };
  return <div className="bc-call-survey" role="dialog" aria-label={t("call.surveyTitle")}>
    <h2>{t("call.surveyTitle")}</h2>
    <div className="bc-call-survey-choices" role="group" aria-label={t("call.surveyTitle")}>
      <button type="button" aria-pressed={rating === 5} aria-label={t("call.surveyGood")} title={t("call.surveyGood")} onClick={() => setRating(5)}><LikeOutlined /></button>
      <button type="button" aria-pressed={rating === 1} aria-label={t("call.surveyPoor")} title={t("call.surveyPoor")} onClick={() => setRating(1)}><DislikeOutlined /></button>
    </div>
    {rating !== null && <label>{t("call.surveyComment")}
      <textarea value={comment} maxLength={1000} onChange={(e) => setComment(e.target.value)} /></label>}
    <div className="bc-call-survey-actions">
      <button type="button" onClick={onDone}>{t("call.surveyDismiss")}</button>
      <button type="button" className="bc-primary" disabled={rating === null} onClick={send}>{t("call.surveySend")}</button>
    </div>
  </div>;
}
