import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { createPortal } from "react-dom";
import { useTranslation } from "react-i18next";
import { meetingsApi } from "../../api/meetings";
import { CopyMeetingLink } from "./CopyMeetingLink";
import "./CalendarWorkspace.css";

/** A meeting's ID, passcode and link, to read out or copy (T-1000). */
export function MeetingJoinFacts({ meetingId, joinCode, passcode, link }: { meetingId: string; joinCode: string; passcode?: string | null; link: string }) {
  const { t } = useTranslation();
  return <dl className="bc-meeting-join-facts">
    <dt>{t("meeting.joinCode")}</dt><dd>{joinCode.replace(/(\d{3})(?=\d)/g, "$1 ")}</dd>
    {passcode && <><dt>{t("meeting.passcode")}</dt><dd>{passcode}</dd></>}
    <dt>{t("meeting.link")}</dt><dd><code>{link}</code> <CopyMeetingLink meetingId={meetingId} link={link} /></dd>
  </dl>;
}

/** "Joining information" of a meeting (T-1000): its ID and link for everyone who sees it, the passcode and "Renew" for its organisers. */
export function MeetingJoinInfoButton({ meetingId, title }: { meetingId: string; title: string }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return <>
    <button type="button" aria-haspopup="dialog" onClick={() => setOpen(true)}>{t("meeting.joinInfo")}</button>
    {open && createPortal(<MeetingJoinInfoDialog meetingId={meetingId} title={title} onClose={() => setOpen(false)} />, document.body)}
  </>;
}

export function MeetingJoinInfoDialog({ meetingId, title, onClose }: { meetingId: string; title: string; onClose: () => void }) {
  const { t } = useTranslation();
  const queries = useQueryClient();
  // Never kept: the passcode leaves the page with the dialog.
  const info = useQuery({ queryKey: ["meeting-join-info", meetingId], queryFn: () => meetingsApi.joinInfo(meetingId), gcTime: 0, staleTime: 0 });
  const [step, setStep] = useState<"idle" | "asking" | "renewing" | "renewed">("idle");
  const [error, setError] = useState<string | null>(null);
  const renew = () => {
    setStep("renewing");
    setError(null);
    void meetingsApi.renewJoinInfo(meetingId).then((renewed) => {
      queries.setQueryData(["meeting-join-info", meetingId], renewed);
      setStep("renewed");
    }).catch((failure: unknown) => { setError(failure instanceof Error ? failure.message : t("meeting.failed")); setStep("asking"); });
  };
  const m = info.data;
  return <div className="bc-meeting-dialog" role="dialog" aria-modal="true" aria-label={t("meeting.joinInfo")}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <h2>{t("meeting.joinInfo")}</h2>
    <p>{title}</p>
    {info.isPending && <p role="status">{t("meeting.joinInfoLoading")}</p>}
    {info.isError && <p role="alert">{t("meeting.joinInfoFailed")}</p>}
    {m && <>
      <MeetingJoinFacts meetingId={meetingId} joinCode={m.joinCode} passcode={m.passcode} link={m.link} />
      <p className="bc-meeting-hint">{t(m.link.includes("#k=") ? "meeting.linkOpens" : "meeting.linkAsks")}</p>
      {m.canRenew && !m.passcode && <p className="bc-meeting-hint">{t("meeting.passcodeUnknown")}</p>}
      {step === "renewed" && <p role="status">{t("meeting.renewed")}</p>}
      {(step === "asking" || step === "renewing") && <p>{t("meeting.renewAsk")}</p>}
      {error && <p role="alert">{error}</p>}
    </>}
    <div className="bc-meeting-actions">
      {m?.canRenew && (step === "idle" || step === "renewed") && <button type="button" onClick={() => setStep("asking")}>{t("meeting.renew")}</button>}
      {(step === "asking" || step === "renewing") && <>
        <button type="button" disabled={step === "renewing"} onClick={() => setStep("idle")}>{t("meeting.renewKeep")}</button>
        <button type="button" className="bc-primary" disabled={step === "renewing"} onClick={renew}>{t("meeting.renewNow")}</button>
      </>}
      {(step === "idle" || step === "renewed") && <button type="button" className="bc-primary" autoFocus onClick={onClose}>{t("meeting.done")}</button>}
    </div>
  </div>;
}
