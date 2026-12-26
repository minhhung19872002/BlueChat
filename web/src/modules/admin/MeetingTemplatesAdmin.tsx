import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingLabelsApi } from "../../api/meetingLabels";
import type { MeetingOptions } from "../../api/meetings";
import { meetingTemplatesApi, type MeetingTemplate } from "../../api/meetingTemplates";

const MAX_TEMPLATES = 50;

/** The options a template may set: a choice among values, or on/off. */
const CHOICES: Partial<Record<keyof MeetingOptions, { values: readonly string[]; prefix: string }>> = {
  lobbyBypass: { values: ["Organizers", "Invited", "Organization", "Everyone"], prefix: "bypass_" },
  lobbyAdmitters: { values: ["OrganizersAndPresenters", "Organizers"], prefix: "admitters_" },
  presenters: { values: ["Organizers", "Organization", "Everyone"], prefix: "presenters_" },
  chat: { values: ["On", "InMeetingOnly", "Off"], prefix: "chat_" },
  recorders: { values: ["OrganizersAndPresenters", "Organizers", "NoOne"], prefix: "recorders_" },
};
const SWITCHES: (keyof MeetingOptions)[] = ["attendeeMic", "attendeeCamera", "reactions", "raiseHands", "qaOff", "recordAutomatically", "preventCopying",
  "watermarkVideo", "watermarkSharedContent", "hideAttendeeNames", "attendanceReport", "endToEndEncryption", "simultaneousSharing"];
const KEYS: (keyof MeetingOptions)[] = [...(Object.keys(CHOICES) as (keyof MeetingOptions)[]), ...SWITCHES, "labelId"];

type Row = { set: boolean; value: string | boolean; locked: boolean; hidden: boolean };

/**
 * Meeting templates (T-608; Microsoft Learn "Create a custom meeting template in Microsoft Teams", read 2026-12-15): values for meeting
 * options, each optionally locked ("the meeting organizer can't change the option") or hidden; up to 50.
 */
export function MeetingTemplatesAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: ["admin-meeting-templates"], queryFn: meetingTemplatesApi.all });
  const labels = useQuery({ queryKey: ["meeting-labels"], queryFn: meetingLabelsApi.list, enabled: canEdit });
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [rows, setRows] = useState<Partial<Record<keyof MeetingOptions, Row>>>({});
  const [error, setError] = useState<string | null>(null);
  const row = (key: keyof MeetingOptions): Row => rows[key] ?? { set: false, value: CHOICES[key]?.values[0] ?? (key === "labelId" ? labels.data?.[0]?.id ?? "" : true), locked: false, hidden: false };
  const change = (key: keyof MeetingOptions, patch: Partial<Row>) => setRows((r) => ({ ...r, [key]: { ...row(key), ...patch } }));
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-meeting-templates"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const label = (key: keyof MeetingOptions) => t(key === "labelId" ? "meetingOptions.label" : `meetingOptions.${key}`);
  const list: MeetingTemplate[] = templates.data ?? [];
  const keys = KEYS.filter((key) => key !== "labelId" || (labels.data?.length ?? 0) > 0);
  return <section className="bc-admin-section" aria-label={t("admin.meetingTemplates.title")}>
    <h2>{t("admin.meetingTemplates.title")}</h2>
    <p className="bc-admin-hint">{t("admin.meetingTemplates.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {list.map((template) => <li key={template.id} aria-label={template.name}>
        <strong>{template.name}</strong>{template.description && <span> — {template.description}</span>}
        <small className="bc-admin-hint">{Object.keys(template.values).map((key) => label(key as keyof MeetingOptions)
          + (template.locked.includes(key as keyof MeetingOptions) ? ` (${t("admin.meetingTemplates.locked")})` : "")
          + (template.hidden.includes(key as keyof MeetingOptions) ? ` (${t("admin.meetingTemplates.hidden")})` : "")).join(" · ")}</small>
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { if (window.confirm(t("admin.meetingTemplates.confirmDelete", { name: template.name }))) void run(meetingTemplatesApi.remove(template.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {templates.data?.length === 0 && <p>{t("admin.meetingTemplates.none")}</p>}
    {canEdit && list.length < MAX_TEMPLATES && <form className="bc-admin-form" aria-label={t("admin.meetingTemplates.add")} onSubmit={(event) => {
      event.preventDefault();
      const chosen = keys.filter((key) => row(key).set);
      void run(meetingTemplatesApi.create({
        name: name.trim(), description: description.trim() || null,
        values: Object.fromEntries(chosen.map((key) => [key, row(key).value])) as Partial<MeetingOptions>,
        locked: chosen.filter((key) => row(key).locked), hidden: chosen.filter((key) => row(key).hidden),
      })).then(() => { setName(""); setDescription(""); setRows({}); }).catch(() => undefined);
    }}>
      <label>{t("admin.meetingTemplates.name")}<input value={name} maxLength={64} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.meetingTemplates.description")}<input value={description} maxLength={256} onChange={(e) => setDescription(e.target.value)} /></label>
      <table className="bc-admin-table bc-admin-template-options">
        <thead><tr><th>{t("admin.meetingTemplates.option")}</th><th>{t("admin.meetingTemplates.value")}</th><th>{t("admin.meetingTemplates.locked")}</th><th>{t("admin.meetingTemplates.hidden")}</th></tr></thead>
        <tbody>{keys.map((key) => {
          const r = row(key);
          const choice = CHOICES[key];
          return <tr key={key} aria-label={label(key)}>
            <td><label><input type="checkbox" checked={r.set} onChange={(e) => change(key, { set: e.target.checked })} />{label(key)}</label></td>
            <td>{choice ? <select aria-label={t("admin.meetingTemplates.value")} value={String(r.value)} disabled={!r.set} onChange={(e) => change(key, { value: e.target.value })}>
              {choice.values.map((v) => <option key={v} value={v}>{t(`meetingOptions.${choice.prefix}${v}`)}</option>)}</select>
              : key === "labelId" ? <select aria-label={t("admin.meetingTemplates.value")} value={String(r.value)} disabled={!r.set} onChange={(e) => change(key, { value: e.target.value })}>
                {labels.data?.map((l) => <option key={l.id} value={l.id}>{l.name}</option>)}</select>
              : <input type="checkbox" aria-label={t("admin.meetingTemplates.value")} checked={r.value === true} disabled={!r.set} onChange={(e) => change(key, { value: e.target.checked })} />}</td>
            <td><input type="checkbox" aria-label={t("admin.meetingTemplates.locked")} checked={r.locked} disabled={!r.set} onChange={(e) => change(key, { locked: e.target.checked })} /></td>
            <td><input type="checkbox" aria-label={t("admin.meetingTemplates.hidden")} checked={r.hidden} disabled={!r.set} onChange={(e) => change(key, { hidden: e.target.checked })} /></td>
          </tr>;
        })}</tbody>
      </table>
      <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("admin.meetingTemplates.add")}</button>
    </form>}
  </section>;
}
