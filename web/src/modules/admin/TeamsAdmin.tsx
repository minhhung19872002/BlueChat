import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api, ApiError } from "../../api/client";
import { adminTeamsApi, type AdminTeam } from "../../api/adminTeams";
import { TeamRole } from "../../api/types";

/**
 * Every team of the organisation (spec §10.2, T-230, docs/00 D55): find one, see ownerless or recently deleted ones, manage
 * members and owners, archive, delete, restore — with the same rules an owner has.
 */
export function TeamsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [query, setQuery] = useState("");
  const [view, setView] = useState<"all" | "ownerless" | "deleted">("all");
  const teams = useQuery({ queryKey: ["admin-teams", query, view], queryFn: () => adminTeamsApi.list(query, view === "ownerless", view === "deleted") });
  const [open, setOpen] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    void work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-teams"] }))
      .then(() => queryClient.invalidateQueries({ queryKey: ["admin-team-members"] }))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  return (
    <section className="bc-admin-section" aria-label={t("admin.teams.title")}>
      <h2>{t("admin.teams.title")}</h2>
      <div className="bc-admin-filters">
        <label>{t("admin.teams.search")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
        <label>{t("admin.teams.show")}
          <select value={view} onChange={(e) => { setView(e.target.value as typeof view); setOpen(null); }}>
            <option value="all">{t("admin.teams.all")}</option><option value="ownerless">{t("admin.teams.ownerless")}</option>
            <option value="deleted">{t("admin.teams.deleted")}</option>
          </select>
        </label>
      </div>
      {error && <p role="alert">{error}</p>}
      <ul className="bc-admin-list">
        {(teams.data ?? []).map((team) => <li key={team.id}>
          <strong>{team.name}</strong>
          <span>{t("admin.teams.counts", { members: team.members, owners: team.owners, channels: team.channels })}</span>
          {team.owners === 0 && !team.deletedAt && <span className="bc-admin-badge">{t("admin.teams.noOwner")}</span>}
          {team.archived && <span className="bc-admin-badge">{t("admin.teams.archived")}</span>}
          {canEdit && <span className="bc-admin-actions">
            {team.deletedAt ? <button type="button" onClick={() => run(adminTeamsApi.restore(team.id))}>{t("admin.teams.restore")}</button> : <>
              <button type="button" aria-expanded={open === team.id} onClick={() => setOpen(open === team.id ? null : team.id)}>{t("admin.teams.members")}</button>
              <button type="button" onClick={() => run(adminTeamsApi.setArchived(team.id, !team.archived))}>{t(team.archived ? "admin.teams.unarchive" : "admin.teams.archive")}</button>
              <button type="button" onClick={() => { if (window.confirm(t("admin.teams.confirmDelete", { name: team.name }))) run(adminTeamsApi.remove(team.id)); }}>
                {t("admin.teams.delete")}</button>
            </>}
          </span>}
          {open === team.id && <TeamMembers team={team} run={run} />}
        </li>)}
      </ul>
      {teams.data?.length === 0 && <p>{t("admin.teams.none")}</p>}
    </section>
  );
}

function TeamMembers({ team, run }: { team: AdminTeam; run: (work: Promise<unknown>) => void }) {
  const { t } = useTranslation();
  const members = useQuery({ queryKey: ["admin-team-members", team.id], queryFn: () => adminTeamsApi.members(team.id) });
  const [query, setQuery] = useState("");
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: query.trim().length >= 2 });
  const roleName = (role: number) => t(role === TeamRole.Owner ? "admin.teams.owner" : role === TeamRole.Guest ? "admin.teams.guest" : "admin.teams.member");
  return <div className="bc-admin-form" role="group" aria-label={t("admin.teams.membersOf", { name: team.name })}>
    <table className="bc-admin-table">
      <tbody>{(members.data ?? []).map((m) => <tr key={m.userId}>
        <td>{m.displayName}</td>
        <td>{m.role === TeamRole.Guest ? roleName(m.role) : <select aria-label={t("admin.teams.roleOf", { name: m.displayName })} value={m.role}
          onChange={(e) => run(adminTeamsApi.setMember(team.id, m.userId, Number(e.target.value)))}>
          <option value={TeamRole.Owner}>{roleName(TeamRole.Owner)}</option><option value={TeamRole.Member}>{roleName(TeamRole.Member)}</option>
        </select>}</td>
        <td><button type="button" onClick={() => run(adminTeamsApi.removeMember(team.id, m.userId))}>{t("admin.teams.remove")}</button></td>
      </tr>)}</tbody>
    </table>
    <label>{t("admin.teams.add")}<input value={query} placeholder={t("admin.policies.searchPeople")} onChange={(e) => setQuery(e.target.value)} /></label>
    <ul>{(found.data ?? []).filter((p) => !(members.data ?? []).some((m) => m.userId === p.userId)).map((p) => <li key={p.userId}>{p.displayName}{" "}
      <button type="button" onClick={() => { run(adminTeamsApi.setMember(team.id, p.userId, TeamRole.Owner)); setQuery(""); }}>{t("admin.teams.addOwner")}</button>
      <button type="button" onClick={() => { run(adminTeamsApi.setMember(team.id, p.userId, TeamRole.Member)); setQuery(""); }}>{t("admin.teams.addMember")}</button>
    </li>)}</ul>
  </div>;
}
