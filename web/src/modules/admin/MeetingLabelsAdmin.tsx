import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { meetingLabelsApi, type MeetingLabel, type MeetingLabelSettings } from "../../api/meetingLabels";

const MAX_LABELS = 10;
const BYPASS = ["Organizers", "Invited", "Organization", "Everyone"] as const;
const PRESENTERS = ["Organizers", "Organization", "Everyone"] as const;
const RECORDERS = ["OrganizersAndPresenters", "Organizers", "NoOne"] as const;

/** The settings a label enforces, in words, for the list. */
function Enforced({ settings }: { settings: MeetingLabelSettings }) {
  const { t } = useTranslation();
  const parts: string[] = [];
  if (settings.lobbyBypass) parts.push(`${t("meetingOptions.lobbyBypass")}: ${t(`meetingOptions.bypass_${settings.lobbyBypass}`)}`);
  if (settings.presenters) parts.push(`${t("meetingOptions.presenters")}: ${t(`meetingOptions.presenters_${settings.presenters}`)}`);
  if (settings.recorders) parts.push(`${t("meetingOptions.recorders")}: ${t(`meetingOptions.recorders_${settings.recorders}`)}`);
  if (settings.recordAutomatically != null) parts.push(`${t("meetingOptions.recordAutomatically")}: ${t(settings.recordAutomatically ? "admin.meetingLabels.on" : "admin.meetingLabels.off")}`);
  if (settings.preventCopying) parts.push(t("meetingOptions.preventCopying"));
  if (settings.watermark) parts.push(t("admin.meetingLabels.watermark"));
  if (settings.endToEndEncryption) parts.push(t("meetingOptions.endToEndEncryption"));
  return <small className="bc-admin-hint">{parts.length ? parts.join(" · ") : t("admin.meetingLabels.nothingSet")}</small>;
}

/**
 * Sensitivity labels for meetings (T-607; Microsoft Learn "Use sensitivity labels to protect calendar items, Teams meetings, and chat", read
 * 2026-12-15): each sets some meeting options that its meetings' organisers cannot change; one may go on new meetings by default.
 */
export function MeetingLabelsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const labels = useQuery({ queryKey: ["admin-meeting-labels"], queryFn: meetingLabelsApi.list });
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [isDefault, setDefault] = useState(false);
  const [settings, setSettings] = useState<MeetingLabelSettings>({});
  const [error, setError] = useState<string | null>(null);
  const set = (change: MeetingLabelSettings) => setSettings((s) => ({ ...s, ...change }));
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-meeting-labels"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const list: MeetingLabel[] = labels.data ?? [];
  return <section className="bc-admin-section" aria-label={t("admin.meetingLabels.title")}>
    <h2>{t("admin.meetingLabels.title")}</h2>
    <p className="bc-admin-hint">{t("admin.meetingLabels.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {list.map((label) => <li key={label.id} aria-label={label.name}>
        <strong>{label.name}</strong>{label.default && <small> · {t("admin.meetingLabels.isDefault")}</small>}
        {label.description && <span> — {label.description}</span>}
        <Enforced settings={label.settings} />
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { if (window.confirm(t("admin.meetingLabels.confirmDelete", { name: label.name }))) void run(meetingLabelsApi.remove(label.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {labels.data?.length === 0 && <p>{t("admin.meetingLabels.none")}</p>}
    {canEdit && list.length < MAX_LABELS && <form className="bc-admin-form" aria-label={t("admin.meetingLabels.add")} onSubmit={(event) => {
      event.preventDefault();
      void run(meetingLabelsApi.create({ name: name.trim(), description: description.trim() || null, default: isDefault, settings }))
        .then(() => { setName(""); setDescription(""); setDefault(false); setSettings({}); }).catch(() => undefined);
    }}>
      <label>{t("admin.meetingLabels.name")}<input value={name} maxLength={64} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.meetingLabels.description")}<input value={description} maxLength={256} onChange={(e) => setDescription(e.target.value)} /></label>
      <label>{t("meetingOptions.lobbyBypass")}<select value={settings.lobbyBypass ?? ""} onChange={(e) => set({ lobbyBypass: (e.target.value || null) as MeetingLabelSettings["lobbyBypass"] })}>
        <option value="">{t("admin.meetingLabels.notSet")}</option>
        {BYPASS.map((v) => <option key={v} value={v}>{t(`meetingOptions.bypass_${v}`)}</option>)}</select></label>
      <label>{t("meetingOptions.presenters")}<select value={settings.presenters ?? ""} onChange={(e) => set({ presenters: (e.target.value || null) as MeetingLabelSettings["presenters"] })}>
        <option value="">{t("admin.meetingLabels.notSet")}</option>
        {PRESENTERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.presenters_${v}`)}</option>)}</select></label>
      <label>{t("meetingOptions.recorders")}<select value={settings.recorders ?? ""} onChange={(e) => set({ recorders: (e.target.value || null) as MeetingLabelSettings["recorders"] })}>
        <option value="">{t("admin.meetingLabels.notSet")}</option>
        {RECORDERS.map((v) => <option key={v} value={v}>{t(`meetingOptions.recorders_${v}`)}</option>)}</select></label>
      <label>{t("meetingOptions.recordAutomatically")}<select value={settings.recordAutomatically == null ? "" : String(settings.recordAutomatically)}
        onChange={(e) => set({ recordAutomatically: e.target.value === "" ? null : e.target.value === "true" })}>
        <option value="">{t("admin.meetingLabels.notSet")}</option>
        <option value="true">{t("admin.meetingLabels.on")}</option><option value="false">{t("admin.meetingLabels.off")}</option></select></label>
      <label className="bc-meeting-switch"><input type="checkbox" checked={settings.preventCopying === true}
        onChange={(e) => set({ preventCopying: e.target.checked || null })} />{t("meetingOptions.preventCopying")}</label>
      <label className="bc-meeting-switch"><input type="checkbox" checked={settings.watermark === true}
        onChange={(e) => set({ watermark: e.target.checked || null })} />{t("admin.meetingLabels.watermark")}</label>
      {/* "Sensitivity labels can enforce end-to-end encryption even if the policy isn't enabled for the meeting organizer." (T-792) */}
      <label className="bc-meeting-switch"><input type="checkbox" checked={settings.endToEndEncryption === true}
        onChange={(e) => set({ endToEndEncryption: e.target.checked || null })} />{t("meetingOptions.endToEndEncryption")}</label>
      <label className="bc-meeting-switch"><input type="checkbox" checked={isDefault} onChange={(e) => setDefault(e.target.checked)} />{t("admin.meetingLabels.makeDefault")}</label>
      <button type="submit" className="bc-primary" disabled={!name.trim()}>{t("admin.meetingLabels.add")}</button>
    </form>}
  </section>;
}
