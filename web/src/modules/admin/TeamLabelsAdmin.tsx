import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { TeamLabelSharing, teamLabelsApi, type TeamLabel } from "../../api/teamLabels";
import { TeamVisibility } from "../../api/types";
import { TeamLabelRules } from "../teams/TeamLabelSelect";

const MAX_LABELS = 10;
const EMPTY: Omit<TeamLabel, "id"> & { default: boolean } = { default: false, name: "", description: null, privacy: null, allowGuests: true, discoverable: true, sharing: TeamLabelSharing.Any, allowForwarding: true };

/**
 * Sensitivity labels for teams (T-918; Microsoft Learn "Use sensitivity labels to protect collaborative workspaces", updated 2026-12-08,
 * read 2026-12-22): each sets what the owners of its teams cannot change.
 */
export function TeamLabelsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const labels = useQuery({ queryKey: ["team-labels"], queryFn: teamLabelsApi.list });
  const [draft, setDraft] = useState(EMPTY);
  /** The label being changed (T-923); null while adding one. */
  const [editing, setEditing] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const set = (change: Partial<typeof EMPTY>) => setDraft((current) => ({ ...current, ...change }));
  const run = (work: Promise<unknown>, done?: () => void) => {
    setError(null);
    void work.then(() => { done?.(); return queryClient.invalidateQueries({ queryKey: ["team-labels"] }); })
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  const list = labels.data ?? [];
  const reset = () => { setDraft(EMPTY); setEditing(null); };
  return <section className="bc-admin-section" aria-label={t("admin.teamLabels.title")}>
    <h2>{t("admin.teamLabels.title")}</h2>
    <p className="bc-admin-hint">{t("admin.teamLabels.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {list.map((label) => <li key={label.id} aria-label={label.name}>
        <strong>{label.name}</strong>{label.default && <small>{t("admin.teamLabels.isDefault")}</small>}{label.description && <span>{label.description}</span>}
        <TeamLabelRules label={label} />
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { const { id, ...rest } = label; setEditing(id); setDraft({ ...rest, default: rest.default === true }); }}>{t("admin.policies.edit")}</button>
          <button type="button" onClick={() => { if (window.confirm(t("admin.teamLabels.confirmDelete", { name: label.name }))) run(teamLabelsApi.remove(label.id), () => { if (editing === label.id) reset(); }); }}>
            {t("admin.policies.delete")}</button></span>}
      </li>)}
    </ul>
    {labels.data?.length === 0 && <p>{t("admin.meetingLabels.none")}</p>}
    {canEdit && (editing !== null || list.length < MAX_LABELS) && <form className="bc-admin-form" aria-label={t(editing ? "admin.teamLabels.change" : "admin.meetingLabels.add")} onSubmit={(event) => {
      event.preventDefault();
      const label = { ...draft, name: draft.name.trim(), description: draft.description?.trim() || null };
      run(editing ? teamLabelsApi.update(editing, label) : teamLabelsApi.create(label), reset);
    }}>
      <label>{t("admin.meetingLabels.name")}<input value={draft.name} maxLength={64} onChange={(event) => set({ name: event.target.value })} /></label>
      <label>{t("admin.meetingLabels.description")}<input value={draft.description ?? ""} maxLength={256} onChange={(event) => set({ description: event.target.value })} /></label>
      <label>{t("teams.visibility")}<select value={draft.privacy ?? ""} onChange={(event) => set({ privacy: event.target.value === "" ? null : Number(event.target.value) })}>
        <option value="">{t("admin.teamLabels.ownersChoose")}</option>
        <option value={TeamVisibility.Private}>{t("teams.private")}</option><option value={TeamVisibility.Public}>{t("teams.public")}</option></select></label>
      <label>{t("admin.teamLabels.sharing")}<select value={draft.sharing} onChange={(event) => set({ sharing: Number(event.target.value) })}>
        {Object.values(TeamLabelSharing).map((value) => <option key={value} value={value}>{t(value === 0 ? "admin.teamLabels.anyTeam" : `teams.labels.sharing${value}`)}</option>)}</select></label>
      <label><input type="checkbox" checked={draft.allowGuests} onChange={(event) => set({ allowGuests: event.target.checked })} />{t("admin.teamLabels.allowGuests")}</label>
      <label><input type="checkbox" checked={draft.discoverable} onChange={(event) => set({ discoverable: event.target.checked })} />{t("admin.teamLabels.discoverable")}</label>
      <label><input type="checkbox" checked={draft.allowForwarding !== false} onChange={(event) => set({ allowForwarding: event.target.checked })} />{t("admin.teamLabels.allowForwarding")}</label>
      <label><input type="checkbox" checked={draft.default} onChange={(event) => set({ default: event.target.checked })} />{t("admin.teamLabels.makeDefault")}</label>
      {editing && <p className="bc-admin-hint">{t("admin.teamLabels.changeHint")}</p>}
      <div><button type="submit" className="bc-primary" disabled={!draft.name.trim()}>{t(editing ? "admin.policies.save" : "admin.meetingLabels.add")}</button>
      {editing && <>{" "}<button type="button" onClick={reset}>{t("admin.policies.cancel")}</button></>}</div>
    </form>}
  </section>;
}
