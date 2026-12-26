import { useState } from "react";
import { useTranslation } from "react-i18next";
import { NO_LABEL, type TeamLabel } from "../../api/teamLabels";
import { TeamVisibility } from "../../api/types";
import { useSession } from "../../store/session";

/** The label of a team being made (T-923): the organisation's default until another is chosen, and whether one is still missing. */
export function useNewTeamLabel(labels: TeamLabel[]) {
  const required = useSession((s) => s.me?.requireTeamLabel) === true;
  const [picked, setLabelId] = useState<string | null>();
  const fallback = labels.find((label) => label.default)?.id ?? null;
  const labelId = picked === undefined ? fallback : picked;
  return { labelId, setLabelId, missing: required && labels.length > 0 && labelId === null,
    /** What the request carries: "none" is said only where the default would go on. */
    body: labelId ? { labelId } : fallback ? { labelId: NO_LABEL } : {} };
}

/** What a team label enforces, in words (T-918). */
export function TeamLabelRules({ label }: { label: TeamLabel }) {
  const { t } = useTranslation();
  const parts = [
    label.privacy !== null && `${t("teams.visibility")}: ${t(label.privacy === TeamVisibility.Public ? "teams.public" : "teams.private")}`,
    !label.allowGuests && t("teams.labels.noGuests"),
    !label.discoverable && t("teams.labels.hidden"),
    label.allowForwarding === false && t("teams.labels.noForwarding"),
    label.sharing > 0 && t(`teams.labels.sharing${label.sharing}`),
  ].filter(Boolean);
  return <small>{parts.length > 0 ? parts.join(" · ") : t("teams.labels.nothingSet")}</small>;
}

/** Chooses a team's sensitivity label; nothing when the organisation has none. */
export function TeamLabelSelect({ labels, value, onChange, fixed = false }: { labels: TeamLabel[]; value: string | null; onChange: (id: string | null) => void;
  /** The team has shared channels: its label stays (T-923). */ fixed?: boolean }) {
  const { t } = useTranslation();
  const required = useSession((s) => s.me?.requireTeamLabel) === true;
  const chosen = labels.find((label) => label.id === value);
  if (labels.length === 0) return null;
  return <div className="bc-team-label-choice">
    <label>{t("teams.labels.label")}{" "}
      <select value={value ?? ""} disabled={fixed} onChange={(event) => onChange(event.target.value || null)}>
        <option value="" disabled={required}>{t(required ? "meeting.labelChoose" : "teams.labels.none")}</option>
        {labels.map((label) => <option key={label.id} value={label.id}>{label.name}</option>)}
      </select></label>
    {fixed && <small>{t("teams.labels.sharedFixed")}</small>}
    {chosen?.description && <small>{chosen.description}</small>}
    {chosen && <TeamLabelRules label={chosen} />}
  </div>;
}
