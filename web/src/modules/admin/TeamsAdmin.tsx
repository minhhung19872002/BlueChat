import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Fragment, useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { api, ApiError } from "../../api/client";
import { adminTeamsApi, TagManagers, type AdminChannel, type AdminTeam, type TagManagement } from "../../api/adminTeams";
import { NO_LABEL, teamLabelsApi } from "../../api/teamLabels";
import { ChannelType, TeamRole, TeamVisibility, type Team, type TeamSettings } from "../../api/types";
import { TeamLabelSelect, useNewTeamLabel } from "../teams/TeamLabelSelect";
import { TEAM_PERMISSIONS } from "../teams/teamPermissions";

/** The columns of the team list after its name (T-931), as Microsoft Learn "Manage teams" lists them; all but the last two show at first. */
const COLUMNS = ["standard", "private", "shared", "members", "owners", "guests", "privacy", "status", "label", "expires", "description", "id"] as const;
type Column = (typeof COLUMNS)[number];
const COLUMNS_KEY = "bc.admin.teamColumns";
function readColumns(): Column[] {
  try {
    const kept = JSON.parse(localStorage.getItem(COLUMNS_KEY) ?? "null") as unknown;
    if (Array.isArray(kept)) return COLUMNS.filter((column) => kept.includes(column));
  } catch { /* private mode, or something else's value */ }
  return COLUMNS.slice(0, -2);
}

/**
 * Every team of the organisation (spec §10.2, T-230, docs/00 D55): find one, see ownerless or recently deleted ones, manage
 * members and owners, archive, delete, restore — with the same rules an owner has.
 */
export function TeamsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const [query, setQuery] = useState("");
  const [view, setView] = useState<"all" | "ownerless" | "deleted" | "7" | "14" | "30">("all");
  const teams = useQuery({ queryKey: ["admin-teams", query, view], queryFn: () => adminTeamsApi.list(query, view === "ownerless", view === "deleted", Number(view) || null) });
  const [open, setOpen] = useState<{ id: string; panel: "edit" | "members" | "channels" } | null>(null);
  const [adding, setAdding] = useState(false);
  // "Edit columns": which columns this browser shows (T-931).
  const [columns, setColumns] = useState(readColumns);
  const showColumn = (column: Column, on: boolean) => {
    const next = COLUMNS.filter((c) => c === column ? on : columns.includes(c));
    setColumns(next);
    try { localStorage.setItem(COLUMNS_KEY, JSON.stringify(next)); } catch { /* private mode */ }
  };
  const cell = (team: AdminTeam, column: Column) => {
    switch (column) {
      case "standard": return team.channels - (team.privateChannels ?? 0) - (team.sharedChannels ?? 0);
      case "private": return team.privateChannels ?? 0;
      case "shared": return team.sharedChannels ?? 0;
      case "members": return team.members;
      case "owners": return team.owners === 0 && !team.deletedAt ? <span className="bc-admin-badge">{t("admin.teams.noOwner")}</span> : team.owners;
      case "guests": return team.guests ?? 0;
      case "privacy": return t(`teams.${team.visibility === TeamVisibility.Public ? "public" : team.visibility === TeamVisibility.Private ? "private" : "orgWide"}`);
      case "status": return team.deletedAt ? t("admin.teams.isDeleted") : team.archived ? <span className="bc-admin-badge">{t("admin.teams.archived")}</span> : t("admin.teams.active");
      case "label": return team.label ?? "";
      case "expires": return team.expiresAt ? dateFormat(i18n.language, { dateStyle: "medium" }).format(new Date(team.expiresAt)) : "";
      case "description": return team.description ?? "";
      case "id": return <code>{team.id}</code>;
    }
  };
  const [error, setError] = useState<string | null>(null);
  // Deleted teams chosen to come back together (T-917); one that cannot stays chosen and the others still come back.
  const [picked, setPicked] = useState<string[]>([]);
  const [restoring, setRestoring] = useState(false);
  const deleted = (teams.data ?? []).filter((team) => team.deletedAt);
  const chosen = deleted.filter((team) => picked.includes(team.id));
  const restoreChosen = async () => {
    const failed: AdminTeam[] = [];
    for (const team of chosen) {
      try { await adminTeamsApi.restore(team.id); } catch { failed.push(team); }
    }
    setPicked(failed.map((team) => team.id));
    if (failed.length > 0) throw new Error(t("admin.teams.notRestored", { names: failed.map((team) => team.name).join(", ") }));
  };
  const run = (work: Promise<unknown>) => {
    setError(null);
    void work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-teams"] }))
      .then(() => queryClient.invalidateQueries({ queryKey: ["admin-team-members"] }))
      .then(() => queryClient.invalidateQueries({ queryKey: ["admin-team-channels"] }))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  return (
    <section className="bc-admin-section" aria-label={t("admin.teams.title")}>
      <h2>{t("admin.teams.title")}</h2>
      <TeamExpirationSetting canEdit={canEdit} />
      <TaggingSetting canEdit={canEdit} />
      <div className="bc-admin-filters">
        <label>{t("admin.teams.search")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
        <label>{t("admin.teams.show")}
          <select value={view} onChange={(e) => { setView(e.target.value as typeof view); setOpen(null); }}>
            <option value="all">{t("admin.teams.all")}</option><option value="ownerless">{t("admin.teams.ownerless")}</option>
            <option value="deleted">{t("admin.teams.deleted")}</option>
            {(["7", "14", "30"] as const).map((days) => <option key={days} value={days}>{t("admin.teams.expiringIn", { days })}</option>)}
          </select>
        </label>
      </div>
      {canEdit && <button type="button" aria-expanded={adding} onClick={() => setAdding(!adding)}>{t("admin.teams.addTeam")}</button>}
      {adding && <NewTeam run={(work) => run(work.then(() => setAdding(false)))} />}
      {error && <p role="alert">{error}</p>}
      {canEdit && deleted.length > 1 && <div className="bc-admin-actions" role="group" aria-label={t("admin.teams.restoreSeveral")}>
        <label><input type="checkbox" checked={chosen.length === deleted.length} onChange={(event) => setPicked(event.target.checked ? deleted.map((team) => team.id) : [])} /> {t("admin.teams.chooseAll")}</label>
        <button type="button" disabled={chosen.length === 0 || restoring} onClick={() => {
          setError(null);
          setRestoring(true);
          void restoreChosen().catch((e: unknown) => setError(e instanceof Error ? e.message : t("error.generic")))
            .then(() => queryClient.invalidateQueries({ queryKey: ["admin-teams"] })).finally(() => setRestoring(false));
        }}>{t("admin.teams.restoreChosen", { count: chosen.length })}</button></div>}
      <details className="bc-admin-columns"><summary>{t("admin.teams.editColumns")}</summary>
        <fieldset><legend>{t("admin.teams.columnsShown")}</legend>
          {COLUMNS.map((column) => <label key={column}><input type="checkbox" checked={columns.includes(column)} onChange={(event) => showColumn(column, event.target.checked)} /> {t(`admin.teams.column.${column}`)}</label>)}
        </fieldset></details>
      {(teams.data ?? []).length > 0 && <div className="bc-admin-table-scroll"><table className="bc-admin-table">
        <thead><tr><th>{t("teams.name")}</th>{columns.map((column) => <th key={column}>{t(`admin.teams.column.${column}`)}</th>)}{canEdit && <th>{t("admin.teams.column.actions")}</th>}</tr></thead>
        <tbody>{(teams.data ?? []).map((team) => <Fragment key={team.id}><tr><td>
          {canEdit && team.deletedAt && deleted.length > 1 && <input type="checkbox" aria-label={t("admin.teams.choose", { name: team.name })} checked={picked.includes(team.id)}
            onChange={() => setPicked(picked.includes(team.id) ? picked.filter((id) => id !== team.id) : [...picked, team.id])} />}
          <strong>{team.name}</strong>
          </td>{columns.map((column) => <td key={column}>{cell(team, column)}</td>)}
          {canEdit && <td><span className="bc-admin-actions">
            {team.deletedAt ? <button type="button" onClick={() => run(adminTeamsApi.restore(team.id))}>{t("admin.teams.restore")}</button> : <>
              {(["edit", "members", "channels"] as const).map((panel) => <button key={panel} type="button" aria-expanded={open?.id === team.id && open.panel === panel}
                onClick={() => setOpen(open?.id === team.id && open.panel === panel ? null : { id: team.id, panel })}>{t(`admin.teams.${panel}`)}</button>)}
              {team.expiresAt && <button type="button" onClick={() => run(adminTeamsApi.renew(team.id))}>{t("teams.renewNow")}</button>}
              <button type="button" onClick={() => run(adminTeamsApi.setArchived(team.id, !team.archived))}>{t(team.archived ? "admin.teams.unarchive" : "admin.teams.archive")}</button>
              <button type="button" onClick={() => { if (window.confirm(t("admin.teams.confirmDelete", { name: team.name }))) run(adminTeamsApi.remove(team.id)); }}>
                {t("admin.teams.delete")}</button>
            </>}
          </span></td>}</tr>
          {open?.id === team.id && <tr><td colSpan={columns.length + 2}>{open.panel === "edit" ? <TeamEdit team={team} run={(work) => run(work.then(() => setOpen(null)))} />
            : open.panel === "members" ? <TeamMembers team={team} run={run} /> : <TeamChannels team={team} run={run} />}</td></tr>}
        </Fragment>)}</tbody>
      </table></div>}
      {teams.data?.length === 0 && <p>{t("admin.teams.none")}</p>}
    </section>
  );
}

const useLabels = () => useQuery({ queryKey: ["team-labels"], queryFn: teamLabelsApi.list }).data ?? [];

/** "Add a new team" for its owners (T-907): the admin is not in it unless chosen. */
function NewTeam({ run }: { run: (work: Promise<unknown>) => void }) {
  const { t } = useTranslation();
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const labels = useLabels();
  const fresh = useNewTeamLabel(labels);
  const [asked, setVisibility] = useState<number>(TeamVisibility.Private);
  const privacy = labels.find((label) => label.id === fresh.labelId)?.privacy ?? null;
  const visibility = privacy ?? asked;
  const [owners, setOwners] = useState<{ userId: string; displayName: string }[]>([]);
  const [query, setQuery] = useState("");
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: query.trim().length >= 2 });
  return <form className="bc-admin-form" aria-label={t("admin.teams.addTeam")} onSubmit={(event) => {
    event.preventDefault();
    run(adminTeamsApi.create({ name: name.trim(), description: description.trim() || null, visibility, firstChannelName: t("admin.teams.firstChannel"),
      ownerIds: owners.map((owner) => owner.userId), ...fresh.body }));
  }}>
    <label>{t("teams.name")}<input value={name} maxLength={256} onChange={(event) => setName(event.target.value)} /></label>
    <label>{t("teams.description")}<textarea value={description} maxLength={1024} onChange={(event) => setDescription(event.target.value)} /></label>
    <TeamLabelSelect labels={labels} value={fresh.labelId} onChange={fresh.setLabelId} />
    <label>{t("teams.visibility")}
      <select value={visibility} disabled={privacy !== null} onChange={(event) => setVisibility(Number(event.target.value))}>
        <option value={TeamVisibility.Private}>{t("teams.private")}</option><option value={TeamVisibility.Public}>{t("teams.public")}</option>
      </select></label>
    <label>{t("admin.teams.newOwners")}<input value={query} placeholder={t("admin.policies.searchPeople")} onChange={(event) => setQuery(event.target.value)} /></label>
    {query.trim().length >= 2 && <ul>{(found.data ?? []).filter((p) => !owners.some((o) => o.userId === p.userId)).map((p) => <li key={p.userId}>
      <button type="button" onClick={() => { setOwners([...owners, { userId: p.userId, displayName: p.displayName }]); setQuery(""); }}>{p.displayName}</button></li>)}</ul>}
    {owners.length > 0 && <ul>{owners.map((o) => <li key={o.userId}>{o.displayName}{" "}
      <button type="button" aria-label={t("admin.teams.removeOwner", { name: o.displayName })} onClick={() => setOwners(owners.filter((x) => x.userId !== o.userId))}>{t("admin.teams.remove")}</button></li>)}</ul>}
    <button type="submit" disabled={!name.trim() || owners.length === 0 || fresh.missing}>{t("admin.teams.create")}</button>
  </form>;
}

/** A team's name, description, privacy and what its members and guests may do, for an admin outside it (T-898). */
function TeamEdit({ team, run }: { team: AdminTeam; run: (work: Promise<unknown>) => void }) {
  const loaded = useQuery({ queryKey: ["admin-team", team.id], queryFn: () => adminTeamsApi.get(team.id), gcTime: 0 });
  return loaded.data ? <TeamEditForm team={loaded.data} run={run} /> : null;
}

function TeamEditForm({ team, run }: { team: Team; run: (work: Promise<unknown>) => void }) {
  const { t } = useTranslation();
  const [name, setName] = useState(team.name);
  const [description, setDescription] = useState(team.description ?? "");
  const labels = useLabels();
  const [labelId, setLabelId] = useState<string | null>(team.label?.id ?? null);
  const [asked, setVisibility] = useState<number>(team.visibility);
  const privacy = labels.find((label) => label.id === labelId)?.privacy ?? null;
  const visibility = privacy ?? asked;
  const [settings, setSettings] = useState<TeamSettings>(team.settings);
  const tags = (key: string) => key.endsWith("ManageTags");
  return <form className="bc-admin-form" aria-label={t("admin.teams.editOf", { name: team.name })} onSubmit={(event) => {
    event.preventDefault();
    run(adminTeamsApi.update(team.id, { name: name.trim(), description: description.trim() || null, visibility, settings,
      ...(labelId !== (team.label?.id ?? null) ? { labelId: labelId ?? NO_LABEL } : {}) }));
  }}>
    <label>{t("teams.name")}<input value={name} maxLength={256} onChange={(event) => setName(event.target.value)} /></label>
    <label>{t("teams.description")}<textarea value={description} maxLength={1024} onChange={(event) => setDescription(event.target.value)} /></label>
    <TeamLabelSelect labels={team.visibility === TeamVisibility.OrgWide ? labels.filter((label) => label.privacy === null) : labels} value={labelId} onChange={setLabelId}
      fixed={!!team.label && team.channels.some((channel) => channel.type === ChannelType.Shared)} />
    {team.visibility !== TeamVisibility.OrgWide && <label>{t("teams.visibility")}
      <select value={visibility} disabled={privacy !== null} onChange={(event) => setVisibility(Number(event.target.value))}>
        <option value={TeamVisibility.Private}>{t("teams.private")}</option><option value={TeamVisibility.Public}>{t("teams.public")}</option>
      </select></label>}
    <fieldset><legend>{t("teams.permissions")}</legend>
      {TEAM_PERMISSIONS.filter(([key]) => team.tagsEnabled !== false || !tags(key)).map(([key, label]) => <label key={key}>
        <input type="checkbox" checked={settings[key] ?? !key.startsWith("guests")} disabled={tags(key) && team.tagsLocked}
          onChange={(event) => setSettings({ ...settings, [key]: event.target.checked })} /> {t(label)}</label>)}
    </fieldset>
    <button type="submit" disabled={!name.trim()}>{t("teams.save")}</button>
  </form>;
}

/** A team's channels for admins (T-230): private and shared ones with their own people counts; rename, delete, restore. */
function TeamChannels({ team, run }: { team: AdminTeam; run: (work: Promise<unknown>) => void }) {
  const { t } = useTranslation();
  const channels = useQuery({ queryKey: ["admin-team-channels", team.id], queryFn: () => adminTeamsApi.channels(team.id) });
  const typeName = (type: number) => t(type === 1 ? "admin.teams.private" : type === 2 ? "admin.teams.shared" : "admin.teams.standard");
  const [peopleOf, setPeopleOf] = useState<string | null>(null);
  const shown = (channels.data ?? []).find((c) => c.id === peopleOf && !c.deletedAt);
  return <div className="bc-admin-form" role="group" aria-label={t("admin.teams.channelsOf", { name: team.name })}>
    <table className="bc-admin-table">
      <tbody>{(channels.data ?? []).map((c) => <tr key={c.id}>
        <td>{c.name}{c.deletedAt && <span className="bc-admin-badge">{t("admin.teams.deletedBadge")}</span>}</td>
        <td>{typeName(c.type)}</td>
        <td>{t("admin.teams.channelCounts", { members: c.members, owners: c.owners })}</td>
        <td>{c.deletedAt
          ? <button type="button" onClick={() => run(adminTeamsApi.restoreChannel(team.id, c.id))}>{t("admin.teams.restore")}</button>
          : <>
            {c.type !== 0 && <button type="button" aria-expanded={peopleOf === c.id}
              onClick={() => setPeopleOf(peopleOf === c.id ? null : c.id)}>{t("admin.teams.channelPeople")}</button>}
            {!c.isGeneral && <button type="button" onClick={() => {
              const name = window.prompt(t("admin.teams.renamePrompt"), c.name);
              if (name?.trim() && name.trim() !== c.name) run(adminTeamsApi.updateChannel(team.id, c.id, name.trim(), c.description));
            }}>{t("admin.teams.rename")}</button>}
            {!c.isGeneral && <button type="button" onClick={() => {
              if (window.confirm(t("admin.teams.confirmDeleteChannel", { name: c.name }))) run(adminTeamsApi.removeChannel(team.id, c.id));
            }}>{t("admin.teams.delete")}</button>}
          </>}</td>
      </tr>)}</tbody>
    </table>
    {shown && <ChannelPeople team={team} channel={shown} run={run} />}
  </div>;
}

/**
 * A private or shared channel's own people for an admin outside it (T-230): roles changed, people added or removed with the
 * channel owner's rules (it keeps an owner). A private channel takes people of its team; a shared one anyone of the organisation.
 */
function ChannelPeople({ team, channel, run }: { team: AdminTeam; channel: AdminChannel; run: (work: Promise<unknown>) => void }) {
  const { t } = useTranslation();
  const members = useQuery({ queryKey: ["admin-channel-members", channel.id], queryFn: () => adminTeamsApi.channelMembers(team.id, channel.id) });
  const teamPeople = useQuery({ queryKey: ["admin-team-members", team.id], queryFn: () => adminTeamsApi.members(team.id), enabled: channel.type === 1 });
  const [query, setQuery] = useState("");
  const typed = query.trim().toLocaleLowerCase();
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: channel.type !== 1 && typed.length >= 2 });
  const candidates = (channel.type === 1 ? (teamPeople.data ?? []).filter((p) => typed.length > 0 && p.displayName.toLocaleLowerCase().includes(typed))
    : found.data ?? []).filter((p) => !(members.data ?? []).some((m) => m.userId === p.userId));
  const change = (work: Promise<unknown>) => run(work.then(() => members.refetch()));
  const roleName = (role: number) => t(role === 0 ? "admin.teams.owner" : "admin.teams.member");
  return <div className="bc-admin-form" role="group" aria-label={t("admin.teams.channelPeopleOf", { name: channel.name })}>
    <table className="bc-admin-table">
      <tbody>{(members.data ?? []).map((m) => <tr key={m.userId}>
        <td>{m.displayName}</td>
        <td><select aria-label={t("admin.teams.roleOf", { name: m.displayName })} value={m.role}
          onChange={(e) => change(adminTeamsApi.setChannelMember(team.id, channel.id, m.userId, Number(e.target.value)))}>
          <option value={0} disabled={m.external}>{roleName(0)}</option><option value={1}>{roleName(1)}</option>
        </select></td>
        <td><button type="button" onClick={() => change(adminTeamsApi.removeChannelMember(team.id, channel.id, m.userId))}>{t("admin.teams.remove")}</button></td>
      </tr>)}</tbody>
    </table>
    <label>{t("admin.teams.add")}<input value={query} onChange={(e) => setQuery(e.target.value)} /></label>
    <ul>{candidates.map((p) => <li key={p.userId}>{p.displayName}{" "}
      <button type="button" onClick={() => { change(adminTeamsApi.setChannelMember(team.id, channel.id, p.userId, 0)); setQuery(""); }}>{t("admin.teams.addOwner")}</button>
      <button type="button" onClick={() => { change(adminTeamsApi.setChannelMember(team.id, channel.id, p.userId, 1)); setQuery(""); }}>{t("admin.teams.addMember")}</button>
    </li>)}</ul>
  </div>;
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

/**
 * Who manages tags (T-895; Microsoft Learn "Manage tags in Microsoft Teams", updated 2026-10-07, read 2026-12-22: Teams settings >
 * Tagging, "Team owners and members" by default), and whether team owners may choose for their team.
 */
export function TaggingSetting({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const tagging = useQuery({ queryKey: ["admin-team-tagging"], queryFn: adminTeamsApi.tagging });
  const [failed, setFailed] = useState(false);
  if (!tagging.data) return null;
  const save = (value: TagManagement) => {
    setFailed(false);
    void adminTeamsApi.setTagging(value).then((saved) => queryClient.setQueryData(["admin-team-tagging"], saved), () => setFailed(true));
  };
  const { managers, ownersCanChange } = tagging.data;
  return <fieldset className="bc-admin-filters" disabled={!canEdit}>
    <legend>{t("admin.teams.tagging")}</legend>
    <label>{t("admin.teams.tagManagers")}
      <select value={managers} onChange={(event) => save({ managers: Number(event.target.value), ownersCanChange })}>
        {(["OwnersMembersAndGuests", "OwnersAndMembers", "Owners", "Disabled"] as const).map((key) =>
          <option key={key} value={TagManagers[key]}>{t(`admin.teams.tagManagers${key}`)}</option>)}
      </select></label>
    {managers !== TagManagers.Disabled && <label><input type="checkbox" checked={ownersCanChange}
      onChange={(event) => save({ managers, ownersCanChange: event.target.checked })} /> {t("admin.teams.tagOwnersCanChange")}</label>}
    {failed && <p role="alert">{t("admin.teams.taggingFailed")}</p>}
  </fieldset>;
}

/**
 * The team expiration policy (T-741; Microsoft Learn "Microsoft 365 group expiration policy", updated 2026-03-13): "180, 365 or ... a custom
 * value", "at least 30 days"; "expiration is turned off by default". It covers every team of the organisation.
 */
export function TeamExpirationSetting({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const policy = useQuery({ queryKey: ["admin-team-expiration"], queryFn: adminTeamsApi.expiration });
  const [custom, setCustom] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const days = policy.data?.lifetimeDays ?? null;
  const choice = custom !== null ? "custom" : days === null ? "off" : days === 180 || days === 365 ? String(days) : "custom";
  const save = (value: number | null) => {
    setFailed(false);
    void adminTeamsApi.setExpiration(value).then((saved) => { queryClient.setQueryData(["admin-team-expiration"], saved); setCustom(null); }, () => setFailed(true));
  };
  if (!policy.data) return null;
  return <fieldset className="bc-admin-filters" disabled={!canEdit}>
    <legend>{t("admin.teams.expiration")}</legend>
    <label>{t("admin.teams.lifetime")}
      <select value={choice} onChange={(event) => {
        const value = event.target.value;
        if (value === "custom") { setCustom(String(days ?? 90)); return; }
        save(value === "off" ? null : Number(value));
      }}>
        <option value="off">{t("admin.teams.expirationOff")}</option>
        <option value="180">{t("admin.teams.days", { count: 180 })}</option>
        <option value="365">{t("admin.teams.days", { count: 365 })}</option>
        <option value="custom">{t("admin.teams.customDays")}</option>
      </select></label>
    {choice === "custom" && <label>{t("admin.teams.customDays")}
      <input type="number" min={30} max={3650} value={custom ?? String(days ?? "")} onChange={(event) => setCustom(event.target.value)} />
      <button type="button" disabled={Number(custom ?? days) < 30 || Number(custom ?? days) > 3650} onClick={() => save(Number(custom ?? days))}>{t("admin.teams.saveLifetime")}</button></label>}
    {failed && <p role="alert">{t("admin.teams.expirationFailed")}</p>}
  </fieldset>;
}
