import { Modal } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { fromLocalInput } from "../../format";
import { ApiError } from "../../api/errors";
import type { NewPoll } from "../../api/polls";

const MAX_OPTIONS = 10;

/** Making a poll (T-041): a question, 2–10 answers, multiple selections, record names, share results. */
export function PollDialog({ open, onCreate, onClose }: { open: boolean; onCreate: (poll: NewPoll) => Promise<void>; onClose: () => void }) {
  const { t } = useTranslation();
  const [question, setQuestion] = useState("");
  const [options, setOptions] = useState(["", ""]);
  const [multipleSelections, setMultiple] = useState(false);
  const [recordNames, setRecordNames] = useState(false);
  const [shareResults, setShareResults] = useState(true);
  const [deadline, setDeadline] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const filled = options.map((option) => option.trim()).filter(Boolean);
  const deadlinePast = deadline !== "" && fromLocalInput(deadline).getTime() <= Date.now();
  const valid = question.trim().length > 0 && filled.length >= 2 && !deadlinePast;
  const reset = () => { setQuestion(""); setOptions(["", ""]); setMultiple(false); setRecordNames(false); setShareResults(true); setDeadline(""); setError(null); };
  const send = async () => {
    setBusy(true);
    setError(null);
    try {
      await onCreate({ question: question.trim(), options: filled, multipleSelections, recordNames, shareResults,
        closesAt: deadline ? fromLocalInput(deadline).toISOString() : null });
      reset(); onClose();
    }
    catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); }
    finally { setBusy(false); }
  };
  return <Modal open={open} title={t("poll.new")} onCancel={onClose} okText={t("poll.send")} cancelText={t("poll.cancel")}
    okButtonProps={{ disabled: !valid, loading: busy }} onOk={() => void send()} destroyOnHidden>
    <div className="bc-poll-form">
      <input aria-label={t("poll.question")} placeholder={t("poll.question")} value={question} maxLength={500} onChange={(event) => setQuestion(event.target.value)} />
      {options.map((option, index) => <div key={index} className="bc-poll-option">
        <input aria-label={t("poll.option", { number: index + 1 })} placeholder={t("poll.option", { number: index + 1 })} value={option} maxLength={200}
          onChange={(event) => setOptions((current) => current.map((item, i) => i === index ? event.target.value : item))} />
        {options.length > 2 && <button type="button" className="bc-chat-action" aria-label={t("poll.removeOption", { number: index + 1 })}
          onClick={() => setOptions((current) => current.filter((_, i) => i !== index))}>×</button>}
      </div>)}
      {options.length < MAX_OPTIONS && <button type="button" className="bc-chat-action" onClick={() => setOptions((current) => [...current, ""])}>{t("poll.addOption")}</button>}
      <label><input type="checkbox" checked={multipleSelections} onChange={(event) => setMultiple(event.target.checked)} />{t("poll.multiple")}</label>
      <label><input type="checkbox" checked={recordNames} onChange={(event) => setRecordNames(event.target.checked)} />{t("poll.recordNames")}</label>
      <label><input type="checkbox" checked={shareResults} onChange={(event) => setShareResults(event.target.checked)} />{t("poll.shareResults")}</label>
      <label className="bc-poll-deadline">{t("poll.deadline")}<input type="datetime-local" value={deadline} onChange={(event) => setDeadline(event.target.value)} /></label>
      {deadlinePast && <p className="bc-composer-error" role="alert">{t("poll.deadlinePast")}</p>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </div>
  </Modal>;
}
