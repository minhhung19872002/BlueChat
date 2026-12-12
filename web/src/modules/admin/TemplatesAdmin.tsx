import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api, ApiError } from "../../api/client";
import { adminTeamsApi } from "../../api/adminTeams";
import { TeamVisibility, type TeamSettings, type TeamTemplate } from "../../api/types";

/** The form of one template: channels one per line ("name" or "name: description"). */
interface Draft { id: string | null; name: string; description: string; visibility: number; channels: string; settings: TeamSettings | null }

const MAX_CHANNELS = 15;

function toDraft(template: TeamTemplate | null): Draft {
  return template
    ? { id: template.id, name: template.name, description: template.description ?? "", visibility: template.visibility, settings: template.settings ?? null,
      channels: template.channels.map((c) => c.description ? `${c.name}: ${c.description}` : c.name).join("\n") }
    : { id: null, name: "", description: "", visibility: TeamVisibility.Private, channels: "", settings: null };
}

function channelsOf(text: string) {
  return text.split("\n").map((line) => line.trim()).filter(Boolean).map((line) => {
    const at = line.indexOf(":");
    return at > 0 ? { name: line.slice(0, at).trim(), description: line.slice(at + 1).trim() || null } : { name: line, description: null };
  });
}

/**
 * The organisation's own team templates (T-051, docs/00 D21): admins make them from scratch or from an existing team, change and
 * delete them. BlueChat's built-in templates are listed for reference and cannot be changed. People pick a template when they
 * create a team.
 */
export function TemplatesAdmin() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const templates = useQuery({ queryKey: ["admin-team-templates"], queryFn: api.allTeamTemplates });
  const [draft, setDraft] = useState<Draft | null>(null);
  const [query, setQuery] = useState("");
  const teams = useQuery({ queryKey: ["admin-teams", query, "all"], queryFn: () => adminTeamsApi.list(query, false, false), enabled: query.trim().length >= 2 });
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>, after?: () => void) => {
    setError(null);
    void work.then(() => { after?.(); return queryClient.invalidateQueries({ queryKey: ["admin-team-templates"] }); })
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  const channels = draft ? channelsOf(draft.channels) : [];
  const save = () => {
    if (!draft) return;
    const body = { name: draft.name.trim(), description: draft.description.trim() || null, visibility: draft.visibility, settings: draft.settings, channels };
    run(draft.id ? adminTeamsApi.updateTemplate(draft.id, body) : adminTeamsApi.createTemplate(body), () => setDraft(null));
  };
  return (
    <section className="bc-admin-section" aria-label={t("admin.templates.title")}>
      <h2>{t("admin.templates.title")}</h2>
      <p>{t("admin.templates.hint")}</p>
      {error && <p role="alert">{error}</p>}
      <ul className="bc-admin-list">
        {(templates.data ?? []).map((template) => <li key={template.id}>
          <strong>{template.name}</strong>
          <span>{t("admin.templates.channels", { count: template.channels.length })}</span>
          {template.builtIn && <span className="bc-admin-badge">{t("admin.templates.builtIn")}</span>}
          {/* A new template starting from this one (built-in ones too): a copy, saved as the organisation's own. */}
          <button type="button" aria-label={t("admin.templates.copyOf", { name: template.name })}
            onClick={() => setDraft({ ...toDraft(template), id: null, name: t("admin.templates.copyName", { name: template.name }) })}>{t("admin.templates.copy")}</button>
          {!template.builtIn && <span className="bc-admin-actions">
            <button type="button" onClick={() => setDraft(toDraft(template))}>{t("admin.templates.edit")}</button>
            <button type="button" onClick={() => {
              if (window.confirm(t("admin.templates.confirmDelete", { name: template.name }))) run(adminTeamsApi.deleteTemplate(template.id));
            }}>{t("admin.templates.delete")}</button>
          </span>}
        </li>)}
      </ul>
      {!draft && <button type="button" onClick={() => setDraft(toDraft(null))}>{t("admin.templates.new")}</button>}
      {draft && <div className="bc-admin-form" role="group" aria-label={t(draft.id ? "admin.templates.editing" : "admin.templates.new")}>
        <label>{t("admin.templates.name")}<input value={draft.name} maxLength={256} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
        <label>{t("admin.templates.description")}<textarea value={draft.description} onChange={(e) => setDraft({ ...draft, description: e.target.value })} /></label>
        <label>{t("admin.templates.visibility")}
          <select value={draft.visibility} onChange={(e) => setDraft({ ...draft, visibility: Number(e.target.value) })}>
            <option value={TeamVisibility.Private}>{t("admin.templates.private")}</option>
            <option value={TeamVisibility.Public}>{t("admin.templates.public")}</option>
          </select>
        </label>
        <label>{t("admin.templates.channelList")}<textarea rows={5} value={draft.channels} onChange={(e) => setDraft({ ...draft, channels: e.target.value })} /></label>
        <small>{t("admin.templates.channelHelp", { max: MAX_CHANNELS })}</small>
        <span className="bc-admin-actions">
          <button type="button" disabled={!draft.name.trim() || channels.length > MAX_CHANNELS} onClick={save}>{t("admin.templates.save")}</button>
          <button type="button" onClick={() => setDraft(null)}>{t("admin.templates.cancel")}</button>
        </span>
      </div>}
      <div className="bc-admin-form" role="group" aria-label={t("admin.templates.fromTeam")}>
        <label>{t("admin.templates.fromTeam")}<input value={query} placeholder={t("admin.templates.findTeam")} onChange={(e) => setQuery(e.target.value)} /></label>
        <ul>{(teams.data ?? []).map((team) => <li key={team.id}>{team.name}{" "}
          <button type="button" onClick={() => {
            const name = window.prompt(t("admin.templates.namePrompt"), team.name);
            if (name?.trim()) run(adminTeamsApi.templateFromTeam(team.id, name.trim()), () => setQuery(""));
          }}>{t("admin.templates.makeTemplate")}</button>
        </li>)}</ul>
      </div>
    </section>
  );
}
