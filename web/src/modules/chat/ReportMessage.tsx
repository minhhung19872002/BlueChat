import { FlagOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useSession } from "../../store/session";
import { named as iconName } from "../../layout/iconTips";
import { intoView } from "./intoView";

/** Reasons in the server's order (T-324); kept here so this component needs no API import. */
const REASONS = ["spam", "phishing", "harmful", "other"] as const;

/**
 * Report a message as suspicious (T-324): a reason and an optional note go to the organisation's compliance officers. The reporter is
 * told it was sent; the sender is not told.
 */
export function ReportMessage({ onReport, call = false, people = [] }: {
  onReport: (reason: (typeof REASONS)[number], note: string, participantIds: string[]) => Promise<unknown>;
  /** Reporting a call rather than a message (T-328): the same form under the call's own labels. */
  call?: boolean;
  /** A meeting's "Report participants (optional)" (T-820): the others in it. */
  people?: { userId: string; displayName: string }[] }) {
  const { t } = useTranslation();
  // A message's reasons as my messaging policy allows (T-641): spam and phishing are security concerns, the others compliance ones.
  const security = useSession((state) => state.me?.reportSecurity) !== false;
  const compliance = useSession((state) => state.me?.reportCompliance) !== false;
  const reasons = call ? REASONS : REASONS.filter((value) => value === "spam" || value === "phishing" ? security : compliance);
  const [open, setOpen] = useState(false);
  const [chosen, setReason] = useState<(typeof REASONS)[number]>("spam");
  const reason = reasons.includes(chosen) ? chosen : reasons[0]!;
  const [note, setNote] = useState("");
  const [named, setNamed] = useState<string[]>([]);
  const [state, setState] = useState<"idle" | "sending" | "sent" | "failed">("idle");
  if (reasons.length === 0) return null;
  return <span className="bc-report">
    <button type="button" className="bc-chat-action" {...iconName(t(call ? "report.openCall" : "report.open"))} aria-expanded={open} onClick={() => { setOpen((value) => !value); setState("idle"); }}>
      <FlagOutlined aria-hidden="true" /></button>
    {open && <form ref={intoView} className="bc-report-form" aria-label={t(call ? "report.titleCall" : "report.title")} onSubmit={(event) => {
      event.preventDefault();
      setState("sending");
      void onReport(reason, note, named.filter((id) => people.some((p) => p.userId === id)))
        .then(() => { setState("sent"); setNote(""); setNamed([]); }, () => setState("failed"));
    }}>
      {state === "sent" ? <p role="status">{t("report.sent")}</p> : <>
        <label>{t("report.reason")}<select value={reason} onChange={(event) => setReason(event.target.value as (typeof REASONS)[number])}>
          {reasons.map((value) => <option key={value} value={value}>{t(`report.reasons.${value}`)}</option>)}</select></label>
        {people.length > 0 && <fieldset className="bc-report-people"><legend>{t("report.people")}</legend>
          {people.map((person) => <label key={person.userId}><input type="checkbox" checked={named.includes(person.userId)}
            onChange={(event) => setNamed((list) => event.target.checked ? [...list, person.userId] : list.filter((id) => id !== person.userId))} />
            {" "}{person.displayName}</label>)}
        </fieldset>}
        <label>{t("report.note")}<textarea value={note} maxLength={500} rows={2} onChange={(event) => setNote(event.target.value)} /></label>
        <p className="bc-report-hint">{t(call ? "report.hintCall" : "report.hint")}</p>
        <div className="bc-report-actions">
          <button type="submit" className="bc-chat-action" disabled={state === "sending"}>{t("report.send")}</button>
          <button type="button" className="bc-chat-action" onClick={() => setOpen(false)}>{t("report.cancel")}</button>
        </div>
        {state === "failed" && <p role="alert" className="bc-composer-error">{t("report.failed")}</p>}
      </>}
    </form>}
  </span>;
}
