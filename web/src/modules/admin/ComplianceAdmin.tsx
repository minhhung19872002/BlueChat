import { dateFormat } from "../../format";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api, ApiError } from "../../api/client";
import { complianceApi, RetentionAction, RetentionLocation, type RetentionPolicy } from "../../api/compliance";
import type { Person } from "../../api/types";

/**
 * Retention and legal holds (spec §10.3, T-250, T-251, docs/00 D57): policies that remove old chat or channel messages,
 * what they would remove now, and holds that keep people's chats and teams' channels whatever the policies say.
 */
export function ComplianceAdmin({ canEdit }: { canEdit: boolean }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const policies = useQuery({ queryKey: ["admin-retention"], queryFn: complianceApi.policies });
  const preview = useQuery({ queryKey: ["admin-retention-preview"], queryFn: complianceApi.preview });
  const holds = useQuery({ queryKey: ["admin-holds"], queryFn: complianceApi.holds });
  const [error, setError] = useState<string | null>(null);
  const [draft, setDraft] = useState({ name: "", chats: true, channels: false, chatFiles: false, channelFiles: false, action: RetentionAction.Delete as number, days: 365 });
  const [scope, setScope] = useState<Scope>({ people: [], teams: [] });
  // The policy being changed (T-965); null for a new one.
  const [changing, setChanging] = useState<RetentionPolicy | null>(null);
  const policyName = useRef<HTMLInputElement>(null);
  const closePolicy = () => { setChanging(null); setDraft((d) => ({ ...d, name: "" })); setScope({ people: [], teams: [] }); };
  const [hold, setHold] = useState<{ name: string; people: Pick<Person, "userId" | "displayName">[]; teams: { id: string; name: string }[] }>({ name: "", people: [], teams: [] });
  // The hold being changed (T-963); null for a new one.
  const [editing, setEditing] = useState<string | null>(null);
  const holdName = useRef<HTMLInputElement>(null);
  const closeHold = () => { setEditing(null); setHold({ name: "", people: [], teams: [] }); };
  const [query, setQuery] = useState("");
  const [teamQuery, setTeamQuery] = useState("");
  const teamsFound = useQuery({ queryKey: ["admin-hold-teams", teamQuery], queryFn: () => complianceApi.teams(teamQuery), enabled: teamQuery.trim().length >= 2 });
  const found = useQuery({ queryKey: ["admin-people", query], queryFn: () => api.people(query), enabled: query.trim().length >= 2 });
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => Promise.all(["admin-retention", "admin-retention-preview", "admin-holds"].map((k) => queryClient.invalidateQueries({ queryKey: [k] }))))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  const locations = (flags: number) => [flags & RetentionLocation.Chats ? t("admin.compliance.chats") : null,
    flags & RetentionLocation.ChannelMessages ? t("admin.compliance.channels") : null, flags & RetentionLocation.ChatFiles ? t("admin.compliance.chatFiles") : null,
    flags & RetentionLocation.ChannelFiles ? t("admin.compliance.channelFiles") : null].filter(Boolean).join(", ");
  // Without an org-wide period, policies for some people or teams may still remove items now: their count is shown (BUG-135).
  const after = (days: number | null | undefined, count: number | undefined) =>
    days !== null && days !== undefined ? t("admin.compliance.after", { days, count: count ?? 0 })
      : (count ?? 0) > 0 ? t("admin.compliance.scopedOnly", { count }) : t("admin.compliance.never");
  const actionName = (a: number) => t(a === RetentionAction.Retain ? "admin.compliance.retain" : a === RetentionAction.Delete ? "admin.compliance.delete"
    : "admin.compliance.retainThenDelete");
  const when = dateFormat(i18n.language, { dateStyle: "medium" });
  const p = preview.data;
  return (
    <section className="bc-admin-section" aria-label={t("admin.compliance.title")}>
      <h2>{t("admin.compliance.title")}</h2>
      {error && <p role="alert">{error}</p>}
      <h3>{t("admin.compliance.retention")}</h3>
      <ul className="bc-admin-list">{(policies.data ?? []).map((r) => <li key={r.id}>
        <strong>{r.name}</strong><span>{t("admin.compliance.rule", { locations: locations(r.locations), action: actionName(r.action), days: r.days })}
          {" · "}{(r.userIds?.length ?? 0) + (r.teamIds?.length ?? 0) === 0 ? t("admin.compliance.everyone")
            : t("admin.compliance.scopeOf", { people: r.userIds?.length ?? 0, teams: r.teamIds?.length ?? 0 })}</span>
        {((r.people?.length ?? 0) + (r.teams?.length ?? 0)) > 0 && <small>{[...(r.people ?? []), ...(r.teams ?? [])].map((x) => x.name).join(", ")}</small>}
        {!r.enabled && <span className="bc-admin-badge">{t("admin.compliance.off")}</span>}
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => {
            setChanging(r);
            setDraft({ name: r.name, chats: (r.locations & RetentionLocation.Chats) !== 0, channels: (r.locations & RetentionLocation.ChannelMessages) !== 0,
              chatFiles: (r.locations & RetentionLocation.ChatFiles) !== 0, channelFiles: (r.locations & RetentionLocation.ChannelFiles) !== 0, action: r.action, days: r.days });
            setScope({ people: (r.people ?? []).map((x) => ({ userId: x.id, displayName: x.name })), teams: r.teams ?? [] });
            policyName.current?.focus();
          }}>{t("admin.compliance.editPolicy")}</button>
          <button type="button" onClick={() => {
            if (!r.enabled && r.action !== RetentionAction.Retain && !window.confirm(t("admin.compliance.confirmSave"))) return;
            const { people: _people, teams: _teams, ...policy } = r;
            void run(complianceApi.updatePolicy({ ...policy, enabled: !r.enabled }));
          }}>{t(r.enabled ? "admin.compliance.turnOff" : "admin.compliance.turnOn")}</button>
          <button type="button" onClick={() => { if (changing?.id === r.id) closePolicy(); void run(complianceApi.deletePolicy(r.id)); }}>{t("admin.policies.delete")}</button></span>}
      </li>)}</ul>
      {p && <p role="status">{t("admin.compliance.preview", {
        chats: after(p.chatsAfterDays, p.chatMessages), channels: after(p.channelsAfterDays, p.channelMessages),
      })} {t("admin.compliance.filesPreview", { chats: after(p.chatFilesAfterDays, p.chatFiles), channels: after(p.channelFilesAfterDays, p.channelFiles) })}</p>}
      {canEdit && <form className="bc-admin-form" aria-label={t(changing ? "admin.compliance.editPolicy" : "admin.compliance.newPolicy")} onSubmit={(e) => {
        e.preventDefault();
        const flags = (draft.chats ? RetentionLocation.Chats : 0) | (draft.channels ? RetentionLocation.ChannelMessages : 0)
          | (draft.chatFiles ? RetentionLocation.ChatFiles : 0) | (draft.channelFiles ? RetentionLocation.ChannelFiles : 0);
        if (!window.confirm(t(changing ? "admin.compliance.confirmSave" : "admin.compliance.confirm"))) return;
        const policy = { name: draft.name.trim(), locations: flags, action: draft.action, days: draft.days, enabled: changing?.enabled ?? true,
          userIds: scope.people.map((x) => x.userId), teamIds: scope.teams.map((x) => x.id) };
        void run((changing ? complianceApi.updatePolicy({ id: changing.id, ...policy }) : complianceApi.createPolicy(policy)).then(closePolicy));
      }}>
        <label>{t("admin.policies.name")}<input ref={policyName} value={draft.name} maxLength={200} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
        <label><input type="checkbox" checked={draft.chats} onChange={(e) => setDraft({ ...draft, chats: e.target.checked })} />{t("admin.compliance.chats")}</label>
        <label><input type="checkbox" checked={draft.channels} onChange={(e) => setDraft({ ...draft, channels: e.target.checked })} />{t("admin.compliance.channels")}</label>
        <label><input type="checkbox" checked={draft.chatFiles} onChange={(e) => setDraft({ ...draft, chatFiles: e.target.checked })} />{t("admin.compliance.chatFiles")}</label>
        <label><input type="checkbox" checked={draft.channelFiles} onChange={(e) => setDraft({ ...draft, channelFiles: e.target.checked })} />{t("admin.compliance.channelFiles")}</label>
        <label>{t("admin.compliance.action")}
          <select value={draft.action} onChange={(e) => setDraft({ ...draft, action: Number(e.target.value) })}>
            {[RetentionAction.Retain, RetentionAction.Delete, RetentionAction.RetainThenDelete].map((a) => <option key={a} value={a}>{actionName(a)}</option>)}
          </select></label>
        <label>{t("admin.compliance.days")}<input type="number" min={1} max={36500} value={draft.days} onChange={(e) => setDraft({ ...draft, days: Number(e.target.value) })} /></label>
        <ScopePicker value={scope} onChange={setScope} />
        <div className="bc-admin-actions"><button type="submit" className="bc-primary" disabled={!draft.name.trim() || (!draft.chats && !draft.channels && !draft.chatFiles && !draft.channelFiles)}>{t(changing ? "admin.compliance.savePolicy" : "admin.compliance.add")}</button>
          {changing && <button type="button" onClick={closePolicy}>{t("admin.compliance.cancelEdit")}</button>}</div>
      </form>}

      <h3>{t("admin.compliance.holds")}</h3>
      <ul className="bc-admin-list">{(holds.data ?? []).map((h) => <li key={h.id}>
        <strong>{h.name}</strong>
        <span>{t("admin.compliance.holdOf", { people: h.userIds.length, teams: h.teamIds.length, since: when.format(new Date(h.createdAt)) })}</span>
        <small>{[...(h.people ?? []), ...(h.teams ?? [])].map((x) => x.name).join(", ")}</small>
        {h.releasedAt ? <span className="bc-admin-badge">{h.keptUntil && Date.parse(h.keptUntil) > Date.now()
          ? t("admin.compliance.keptUntil", { until: when.format(new Date(h.keptUntil)) }) : t("admin.compliance.released")}</span>
          : canEdit && <span className="bc-admin-actions"><button type="button" onClick={() => {
            setEditing(h.id);
            setHold({ name: h.name, people: (h.people ?? []).map((x) => ({ userId: x.id, displayName: x.name })), teams: h.teams ?? [] });
            holdName.current?.focus();
          }}>{t("admin.compliance.editHold")}</button>
          <button type="button" onClick={() => { if (editing === h.id) closeHold(); void run(complianceApi.releaseHold(h.id)); }}>{t("admin.compliance.release")}</button></span>}
      </li>)}</ul>
      {canEdit && <form className="bc-admin-form" aria-label={t(editing ? "admin.compliance.editHold" : "admin.compliance.newHold")} onSubmit={(e) => {
        e.preventDefault();
        const [name, userIds, teamIds] = [hold.name.trim(), hold.people.map((x) => x.userId), hold.teams.map((x) => x.id)];
        void run((editing ? complianceApi.updateHold(editing, name, userIds, teamIds) : complianceApi.createHold(name, userIds, teamIds)).then(closeHold));
      }}>
        <label>{t("admin.policies.name")}<input ref={holdName} value={hold.name} maxLength={200} onChange={(e) => setHold({ ...hold, name: e.target.value })} /></label>
        <label>{t("admin.policies.people")}<input value={query} placeholder={t("admin.policies.searchPeople")} onChange={(e) => setQuery(e.target.value)} /></label>
        <ul>{(found.data ?? []).filter((x) => !hold.people.some((y) => y.userId === x.userId)).map((x) => <li key={x.userId}>
          <button type="button" onClick={() => { setHold({ ...hold, people: [...hold.people, x] }); setQuery(""); }}>{x.displayName}</button></li>)}</ul>
        <ul>{hold.people.map((x) => <li key={x.userId}>{x.displayName} <button type="button" aria-label={t("admin.compliance.takeOff", { name: x.displayName })}
          onClick={() => setHold({ ...hold, people: hold.people.filter((y) => y.userId !== x.userId) })}>×</button></li>)}</ul>
        <label>{t("admin.compliance.holdTeams")}<input value={teamQuery} placeholder={t("admin.compliance.searchTeams")} onChange={(e) => setTeamQuery(e.target.value)} /></label>
        <ul>{(teamsFound.data ?? []).filter((x) => !hold.teams.some((y) => y.id === x.id)).map((x) => <li key={x.id}>
          <button type="button" onClick={() => { setHold({ ...hold, teams: [...hold.teams, { id: x.id, name: x.name }] }); setTeamQuery(""); }}>{x.name}</button></li>)}</ul>
        <ul>{hold.teams.map((x) => <li key={x.id}>{x.name} <button type="button" aria-label={t("admin.compliance.takeOff", { name: x.name })}
          onClick={() => setHold({ ...hold, teams: hold.teams.filter((y) => y.id !== x.id) })}>×</button></li>)}</ul>
        <p>{t("admin.compliance.delayHint")}</p>
        <div className="bc-admin-actions"><button type="submit" className="bc-primary" disabled={!hold.name.trim() || (hold.people.length === 0 && hold.teams.length === 0)}>{t(editing ? "admin.compliance.saveHold" : "admin.compliance.addHold")}</button>
          {editing && <button type="button" onClick={closeHold}>{t("admin.compliance.cancelEdit")}</button>}</div>
      </form>}
    </section>
  );
}

type Scope = { people: Pick<Person, "userId" | "displayName">[]; teams: { id: string; name: string }[] };

/** Who a retention policy covers (T-250): people (their chats) and teams (their channels); nobody chosen means everyone. */
function ScopePicker({ value, onChange }: { value: Scope; onChange: (next: Scope) => void }) {
  const { t } = useTranslation();
  const [people, setPeople] = useState("");
  const [teams, setTeams] = useState("");
  const foundPeople = useQuery({ queryKey: ["admin-people", people], queryFn: () => api.people(people), enabled: people.trim().length >= 2 });
  const foundTeams = useQuery({ queryKey: ["admin-hold-teams", teams], queryFn: () => complianceApi.teams(teams), enabled: teams.trim().length >= 2 });
  return <fieldset className="bc-admin-scope"><legend>{t("admin.compliance.scope")}</legend>
    <label>{t("admin.policies.people")}<input value={people} placeholder={t("admin.policies.searchPeople")} onChange={(e) => setPeople(e.target.value)} /></label>
    <ul>{(foundPeople.data ?? []).filter((x) => !value.people.some((y) => y.userId === x.userId)).map((x) => <li key={x.userId}>
      <button type="button" onClick={() => { onChange({ ...value, people: [...value.people, x] }); setPeople(""); }}>{x.displayName}</button></li>)}</ul>
    <label>{t("admin.compliance.holdTeams")}<input value={teams} placeholder={t("admin.compliance.searchTeams")} onChange={(e) => setTeams(e.target.value)} /></label>
    <ul>{(foundTeams.data ?? []).filter((x) => !value.teams.some((y) => y.id === x.id)).map((x) => <li key={x.id}>
      <button type="button" onClick={() => { onChange({ ...value, teams: [...value.teams, { id: x.id, name: x.name }] }); setTeams(""); }}>{x.name}</button></li>)}</ul>
    {value.people.length + value.teams.length === 0 ? <p>{t("admin.compliance.everyone")}</p> : <ul>
      {value.people.map((x) => <li key={x.userId}>{x.displayName} <button type="button" aria-label={t("admin.compliance.takeOut", { name: x.displayName })}
        onClick={() => onChange({ ...value, people: value.people.filter((y) => y.userId !== x.userId) })}>×</button></li>)}
      {value.teams.map((x) => <li key={x.id}>{x.name} <button type="button" aria-label={t("admin.compliance.takeOut", { name: x.name })}
        onClick={() => onChange({ ...value, teams: value.teams.filter((y) => y.id !== x.id) })}>×</button></li>)}</ul>}
  </fieldset>;
}

