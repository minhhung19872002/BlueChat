import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { ApiError } from "../../api/client";
import { messageReportsApi, REPORT_REASONS, REPORT_STATUSES, type MessageReport } from "../../api/messageReports";
import { csv, saveCsv } from "../../api/securityDetections";

/** The reports as CSV (T-526): Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026", read 2026-12-14:
 * "Admins can now view and download signals from messages users report as a security concern". */
export function reportsCsv(reports: MessageReport[], reason: (value: number) => string, status: (value: number) => string): string {
  return csv([["time", "reason", "reported by", "sender", "what", "text", "note", "status", "reviewed", "review note", "participants reported"],
    ...reports.map((report) => [report.createdAt, reason(report.reason), report.reporterName ?? report.reporterId, report.senderName ?? report.senderId,
      report.callId ? "call" : "message", report.callId ? "" : report.text, report.note, status(report.status), report.reviewedAt, report.reviewNote,
      // People named in a meeting report (T-820).
      (report.reported ?? []).map((person) => person.displayName ?? person.userId).join("; ")])]);
}

/**
 * Reported messages (T-324): what people flagged as suspicious, newest first, with the text as it was when reported. Compliance officers
 * close each report as dismissed or acted on, with a note; administrators only see the list. Reviews are audited.
 */
export function MessageReportsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const [status, setStatus] = useState<number | null>(0);
  const [notes, setNotes] = useState<Record<string, string>>({});
  const list = useQuery({ queryKey: ["admin", "message-reports", status], queryFn: () => messageReportsApi.list(status) });
  const review = useMutation({
    mutationFn: ({ id, outcome }: { id: string; outcome: 1 | 2 }) => messageReportsApi.review(id, outcome, notes[id] ?? ""),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ["admin", "message-reports"] }),
  });
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  return <section className="bc-admin-section" aria-label={t("admin.reports.title")}>
    <h2>{t("admin.reports.title")}</h2>
    <p>{t("admin.reports.intro")}</p>
    <div className="bc-admin-filters">
      <label>{t("admin.reports.show")}<select value={status ?? "all"} onChange={(event) => setStatus(event.target.value === "all" ? null : Number(event.target.value))}>
        {REPORT_STATUSES.map((name, index) => <option key={name} value={index}>{t(`admin.reports.status.${name}`)}</option>)}
        <option value="all">{t("admin.reports.all")}</option>
      </select></label>
      <button type="button" disabled={(list.data ?? []).length === 0} onClick={() => saveCsv(reportsCsv(list.data ?? [],
        (value) => t(`report.reasons.${REPORT_REASONS[value] ?? "other"}`), (value) => t(`admin.reports.status.${REPORT_STATUSES[value] ?? "open"}`)),
        "reported-messages.csv")}>{t("admin.reports.download")}</button>
    </div>
    {list.isLoading ? <p>{t("app.loading")}</p> : (list.data ?? []).length === 0 ? <p>{t("admin.reports.none")}</p>
      : <ul className="bc-admin-reports">{list.data!.map((report) => <li key={report.id}>
        <p><strong>{t(`report.reasons.${REPORT_REASONS[report.reason] ?? "other"}`)}</strong> · {when.format(new Date(report.createdAt))} ·{" "}
          {t("admin.reports.by", { reporter: report.reporterName ?? report.reporterId, sender: report.senderName ?? report.senderId ?? "" })}</p>
        {report.callId ? <p><em>{t("admin.reports.call")}</em></p> : <blockquote>{report.text}</blockquote>}
        {(report.reported?.length ?? 0) > 0 && <p>{t("admin.reports.reported", { names: report.reported!.map((p) => p.displayName ?? p.userId).join(", ") })}</p>}
        {report.note && <p>{t("admin.reports.note", { note: report.note })}</p>}
        {report.status === 0 ? canEdit && <div className="bc-admin-filters">
          <label>{t("admin.reports.reviewNote")}<input value={notes[report.id] ?? ""} maxLength={500}
            onChange={(event) => setNotes((current) => ({ ...current, [report.id]: event.target.value }))} /></label>
          <button type="button" disabled={review.isPending} onClick={() => review.mutate({ id: report.id, outcome: 1 })}>{t("admin.reports.dismiss")}</button>
          <button type="button" disabled={review.isPending} onClick={() => review.mutate({ id: report.id, outcome: 2 })}>{t("admin.reports.actioned")}</button>
        </div> : <p>{t(`admin.reports.status.${REPORT_STATUSES[report.status] ?? "open"}`)}{report.reviewedAt && ` · ${when.format(new Date(report.reviewedAt))}`}
          {report.reviewNote && ` · ${report.reviewNote}`}</p>}
      </li>)}</ul>}
    {(list.error ?? review.error) && <p role="alert">{(list.error ?? review.error) instanceof ApiError ? ((list.error ?? review.error) as ApiError).title : t("people.failed")}</p>}
  </section>;
}
