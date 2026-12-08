import { Checkbox, Input, Modal, Radio, Rate, Select } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { ApiError } from "../api/errors";
import { clientPlatform } from "../presence/PresenceHeartbeat";

const AREAS = ["chat", "teams", "meetings", "calls", "files", "notifications", "calendar", "apps", "other"] as const;
const KINDS = ["praise", "problem", "suggestion"] as const;
const MAX_TEXT = 4000;

/** The client kinds of the feedback contract: the Windows app is "desktop". */
const feedbackPlatform = (): "web" | "desktop" | "android" | "ios" => {
  const kind = clientPlatform();
  return kind === "windows" ? "desktop" : kind === "android" || kind === "ios" ? kind : "web";
};

/**
 * Feedback to the organisation's administrators (P-CHAT-14): what kind, an optional rating, the area, the text, and whether the
 * administrators may contact the sender — only then does BlueChat keep who sent it.
 */
export function FeedbackDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const [kind, setKind] = useState<(typeof KINDS)[number]>("problem");
  const [rating, setRating] = useState(0);
  const [area, setArea] = useState<(typeof AREAS)[number]>("chat");
  const [text, setText] = useState("");
  const [contact, setContact] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [sent, setSent] = useState(false);

  const send = async () => {
    setBusy(true);
    setError(null);
    try {
      await api.sendFeedback({
        kind: KINDS.indexOf(kind), rating: rating || null, text: text.trim(), area, platform: feedbackPlatform(), appVersion: __BC_VERSION__,
        contactAllowed: contact,
      });
      setSent(true);
    } catch (e) {
      setError(t(e instanceof ApiError && e.status === 429 ? "feedback.tooMany" : "feedback.failed"));
    } finally {
      setBusy(false);
    }
  };

  if (sent) {
    return <Modal open title={t("feedback.title")} onCancel={onClose} onOk={onClose} okText={t("feedback.close")} cancelButtonProps={{ style: { display: "none" } }}>
      <p role="status">{t("feedback.thanks")}</p>
    </Modal>;
  }

  return <Modal open title={t("feedback.title")} onCancel={onClose} onOk={() => void send()} okText={t("feedback.send")} cancelText={t("feedback.cancel")}
    okButtonProps={{ disabled: !text.trim() || busy, loading: busy }}>
    <p>{t("feedback.intro")}</p>
    <fieldset className="bc-feedback-field">
      <legend>{t("feedback.kind")}</legend>
      <Radio.Group value={kind} onChange={(e) => setKind(e.target.value as (typeof KINDS)[number])}
        options={KINDS.map((value) => ({ value, label: t(`feedback.kinds.${value}`) }))} />
    </fieldset>
    <div className="bc-feedback-field">
      <span id="bc-feedback-rating">{t("feedback.rating")}</span>
      <Rate value={rating} onChange={setRating} allowClear aria-labelledby="bc-feedback-rating" />
    </div>
    <label className="bc-feedback-field">
      <span>{t("feedback.area")}</span>
      <Select value={area} onChange={setArea} aria-label={t("feedback.area")}
        options={AREAS.map((value) => ({ value, label: t(`feedback.areas.${value}`) }))} />
    </label>
    <label className="bc-feedback-field">
      <span>{t("feedback.text")}</span>
      <Input.TextArea value={text} onChange={(e) => setText(e.target.value)} maxLength={MAX_TEXT} showCount rows={5} aria-label={t("feedback.text")} />
    </label>
    <Checkbox checked={contact} onChange={(e) => setContact(e.target.checked)}>{t("feedback.contact")}</Checkbox>
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </Modal>;
}
