import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { webinarsApi, type WebinarMailTemplate } from "../../api/webinars";
import { useSession } from "../../store/session";

/** The registrant mails an organiser may word (T-655), in the order Teams lists its webinar emails. */
export const MAIL_KINDS = ["confirmation", "pending", "waitlisted", "rejected", "cancellation", "update", "reminder", "recording"] as const;
export const MAX_SUBJECT = 200;
export const MAX_BODY = 2000;

/**
 * Wording a webinar's registrant mails (T-655; Microsoft Support "Manage webinar emails in Microsoft Teams", read 2026-12-15: "Select Edit in
 * the row of the email you want to edit", "Select Preview email to see how the email will look to recipients"). Per kind: a subject in
 * place of the usual one and a message above the details. The events policy's AllowEmailEditing may take editing away.
 */
export function WebinarMails({ meetingId, title }: { meetingId: string; title: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const allowed = useSession((s) => s.me?.eventEmailEditing) !== false;
  const saved = useQuery({ queryKey: ["webinar-mails", meetingId], queryFn: () => webinarsApi.mails(meetingId) });
  const [kind, setKind] = useState<string>(MAIL_KINDS[0]);
  const [drafts, setDrafts] = useState<Record<string, WebinarMailTemplate>>({});
  const [status, setStatus] = useState<"saved" | "failed" | null>(null);
  const current = drafts[kind] ?? saved.data?.[kind] ?? {};
  const set = (change: WebinarMailTemplate) => { setStatus(null); setDrafts({ ...drafts, [kind]: { ...current, ...change } }); };
  const save = () => {
    const all = { ...(saved.data ?? {}), ...drafts };
    void webinarsApi.saveMails(meetingId, all).then((next) => {
      queryClient.setQueryData(["webinar-mails", meetingId], next);
      setDrafts({});
      setStatus("saved");
    }).catch(() => setStatus("failed"));
  };
  const subject = current.subject?.trim() || t(`webinar.mail_${kind}Subject`, { title });
  return <fieldset className="bc-webinar-settings bc-webinar-mails">
    <legend>{t("webinar.mails")}</legend>
    {!allowed && <p className="bc-webinar-note">{t("webinar.mailsNotAllowed")}</p>}
    <label>{t("webinar.mailKind")}<select value={kind} onChange={(e) => setKind(e.target.value)}>
      {MAIL_KINDS.map((k) => <option key={k} value={k}>{t(`webinar.mail_${k}`)}</option>)}
    </select></label>
    <label>{t("webinar.mailSender")}<input value={current.senderName ?? ""} maxLength={100} disabled={!allowed}
      placeholder={t("webinar.mailSenderDefault")} onChange={(e) => set({ senderName: e.target.value })} /></label>
    <label>{t("webinar.mailSubject")}<input value={current.subject ?? ""} maxLength={MAX_SUBJECT} disabled={!allowed}
      placeholder={t(`webinar.mail_${kind}Subject`, { title })} onChange={(e) => set({ subject: e.target.value })} /></label>
    <label>{t("webinar.mailBody")}<textarea value={current.body ?? ""} maxLength={MAX_BODY} rows={4} disabled={!allowed}
      onChange={(e) => set({ body: e.target.value })} /></label>
    <section className="bc-webinar-mail-preview" aria-label={t("webinar.mailPreview")}>
      <small>{t("webinar.mailFrom", { name: current.senderName?.trim() || t("webinar.mailSenderDefault") })}</small>
      <strong>{subject}</strong>
      {current.body?.trim() && <p>{current.body.trim()}</p>}
    </section>
    {allowed && <div className="bc-meeting-actions">
      <button type="button" className="bc-primary" disabled={Object.keys(drafts).length === 0} onClick={save}>{t("webinar.mailsSave")}</button>
      {status && <span role={status === "failed" ? "alert" : "status"}>{t(status === "failed" ? "webinar.mailsFailed" : "webinar.mailsSaved")}</span>}
    </div>}
  </fieldset>;
}
