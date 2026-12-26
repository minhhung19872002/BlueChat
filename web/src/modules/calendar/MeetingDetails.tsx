import { useMemo } from "react";
import { useTranslation } from "react-i18next";
import type { Meeting } from "../../api/meetings";
import { PersonFace } from "../../presence/PersonPhoto";
import { SafeHtml } from "../chat/SafeHtml";

/**
 * What a meeting is about and who comes (T-961; Microsoft Support "Schedule a meeting in Microsoft Teams", read 2026-12-25: "Tap a meeting
 * to view details."): the organiser, the details as written, and each invitee with their answer. Closed, it shows how the details begin.
 */
export function MeetingDetails({ meeting }: { meeting: Meeting }) {
  const { t } = useTranslation();
  const html = meeting.descriptionHtml;
  const start = useMemo(() => html ? (new DOMParser().parseFromString(html.replace(/<\/(p|li|h\d|div)>|<br\s*\/?>/gi, "$& "), "text/html").body.textContent ?? "").trim() : "", [html]);
  return (
    <details className="bc-meeting-details">
      <summary><span>{t("meeting.viewDetails")}</span>{start && <span className="bc-meeting-details-start">{start}</span>}</summary>
      {meeting.organizerName && <p>{t("meeting.organizedBy", { name: meeting.organizerName })}</p>}
      {html && start && <SafeHtml html={html} className="bc-meeting-details-text bc-message-body" />}
      {meeting.invitees.length > 0 && <>
        <h5>{t("meeting.attendees", { count: meeting.invitees.length })}</h5>
        <ul>{meeting.invitees.map((i) => <li key={i.userId ?? i.email}>
          <span><PersonFace userId={i.userId} name={i.displayName ?? i.email ?? ""} />{i.displayName ?? i.email}</span>{" "}
          <small>{t(`meeting.response${i.response}`)}{i.required ? "" : ` · ${t("meeting.optional")}`}</small>
        </li>)}</ul>
      </>}
    </details>
  );
}
