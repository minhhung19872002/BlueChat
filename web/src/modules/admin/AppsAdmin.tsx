import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { appsApi, type AppInput, type AppSubmission, type TenantApp } from "../../api/apps";

const EMPTY: AppInput = { name: "", description: null, blueIdClientId: "", contentUrl: "https://", validDomains: [], enabled: true };

/**
 * The organisation's tab apps (T-213, T-214, docs/00 D87): an app is its BlueID client id (its API, api://{id}, pre-authorizes
 * BlueChat at BlueID), the page its tab shows and the hosts that page may run on. Turned off, its tabs are hidden.
 */
export function AppsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const apps = useQuery({ queryKey: ["admin-apps"], queryFn: appsApi.list });
  const [editing, setEditing] = useState<TenantApp | "new" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-apps"] }))
      .then(() => queryClient.invalidateQueries({ queryKey: ["apps"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const input = (app: TenantApp, enabled = app.enabled): AppInput =>
    ({ name: app.name, description: app.description, blueIdClientId: app.blueIdClientId, contentUrl: app.contentUrl, validDomains: app.validDomains, enabled });
  return <section className="bc-admin-section" aria-label={t("admin.apps.title")}>
    <h2>{t("admin.apps.title")}</h2>
    <p className="bc-admin-hint">{t("admin.apps.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <PendingSubmissions canEdit={canEdit} apps={apps.data ?? []} run={run} />
    <ul className="bc-admin-list">
      {(apps.data ?? []).map((app) => <li key={app.id}>
        <strong>{app.name}</strong>{!app.enabled && <span className="bc-admin-badge">{t("admin.apps.off")}</span>}
        <span> · {app.contentUrl} · {t("admin.apps.tabCount", { count: app.tabs })}</span>
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => setEditing(app)}>{t("admin.policies.edit")}</button>
          <button type="button" onClick={() => void run(appsApi.update(app.id, input(app, !app.enabled))).catch(() => undefined)}>
            {app.enabled ? t("admin.apps.turnOff") : t("admin.apps.turnOn")}</button>
          <button type="button" onClick={() => { if (window.confirm(t("admin.apps.confirmDelete", { name: app.name }))) void run(appsApi.remove(app.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {apps.data?.length === 0 && <p>{t("admin.apps.none")}</p>}
    {canEdit && editing === null && <button type="button" onClick={() => setEditing("new")}>{t("admin.apps.new")}</button>}
    {editing !== null && <AppEditor key={editing === "new" ? "new" : editing.id} initial={editing === "new" ? EMPTY : input(editing)}
      onSave={(app) => run(editing === "new" ? appsApi.create(app) : appsApi.update(editing.id, app)).then(() => setEditing(null))}
      onCancel={() => setEditing(null)} />}
  </section>;
}

/**
 * Custom apps people sent for approval (T-214): nothing of one is used until it is published; publishing an update replaces the
 * app's details, rejecting it leaves the published app as it was.
 */
function PendingSubmissions({ canEdit, apps, run }: { canEdit: boolean; apps: TenantApp[]; run: (work: Promise<unknown>) => Promise<unknown> }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const pending = useQuery({ queryKey: ["admin-app-submissions"], queryFn: appsApi.pending });
  const [rejecting, setRejecting] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const decide = (work: Promise<unknown>) =>
    run(work).then(() => queryClient.invalidateQueries({ queryKey: ["admin-app-submissions"] })).then(() => setRejecting(null)).catch(() => undefined);
  const items = pending.data ?? [];
  const current = (s: AppSubmission) => apps.find((a) => a.id === s.appId)?.name;
  return <section className="bc-admin-subsection" aria-label={t("admin.apps.pendingTitle")}>
    <h3>{t("admin.apps.pendingTitle")}</h3>
    {items.length === 0 && <p>{t("admin.apps.pendingNone")}</p>}
    <ul className="bc-admin-list">
      {items.map((s) => <li key={s.id}>
        <strong>{s.name}</strong>
        <span className="bc-admin-badge">{s.appId ? t("admin.apps.updateOf", { name: current(s) ?? s.name }) : t("admin.apps.newApp")}</span>
        <span> · {s.contentUrl} · {s.blueIdClientId} · {t("admin.apps.sentBy", { name: s.submitterName })}</span>
        {s.description && <p className="bc-admin-hint">{s.description}</p>}
        {canEdit && rejecting !== s.id && <span className="bc-admin-actions">
          <button type="button" className="bc-primary" onClick={() => void decide(appsApi.publish(s.id))}>{t("admin.apps.publish")}</button>
          <button type="button" onClick={() => { setRejecting(s.id); setReason(""); }}>{t("admin.apps.reject")}</button>
        </span>}
        {rejecting === s.id && <form className="bc-admin-form" aria-label={t("admin.apps.reject")} onSubmit={(event) => {
          event.preventDefault();
          void decide(appsApi.reject(s.id, reason.trim() || null));
        }}>
          <label>{t("admin.apps.rejectReason")}<input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} /></label>
          <div className="bc-admin-actions">
            <button type="submit">{t("admin.apps.reject")}</button>
            <button type="button" onClick={() => setRejecting(null)}>{t("admin.policies.cancel")}</button>
          </div>
        </form>}
      </li>)}
    </ul>
  </section>;
}

function AppEditor({ initial, onSave, onCancel }: { initial: AppInput; onSave: (app: AppInput) => Promise<unknown>; onCancel: () => void }) {
  const { t } = useTranslation();
  const [app, setApp] = useState(initial);
  const [domains, setDomains] = useState(initial.validDomains.join("\n"));
  const set = (change: Partial<AppInput>) => setApp((current) => ({ ...current, ...change }));
  return <form className="bc-admin-form" aria-label={t("admin.apps.editor")} onSubmit={(event) => {
    event.preventDefault();
    void onSave({ ...app, name: app.name.trim(), description: app.description?.trim() || null, blueIdClientId: app.blueIdClientId.trim(),
      contentUrl: app.contentUrl.trim(), validDomains: domains.split(/\s+/).map((d) => d.trim().toLowerCase()).filter(Boolean) }).catch(() => undefined);
  }}>
    <label>{t("admin.apps.name")}<input value={app.name} maxLength={64} onChange={(e) => set({ name: e.target.value })} /></label>
    <label>{t("admin.apps.description")}<input value={app.description ?? ""} maxLength={500} onChange={(e) => set({ description: e.target.value })} /></label>
    <label>{t("admin.apps.clientId")}<input value={app.blueIdClientId} maxLength={100} onChange={(e) => set({ blueIdClientId: e.target.value })} /></label>
    <label>{t("admin.apps.contentUrl")}<input type="url" value={app.contentUrl} onChange={(e) => set({ contentUrl: e.target.value })} /></label>
    <label>{t("admin.apps.validDomains")}<textarea value={domains} rows={3} placeholder="*.example.com" onChange={(e) => setDomains(e.target.value)} /></label>
    <p className="bc-admin-hint">{t("admin.apps.domainsHint")}</p>
    <label><input type="checkbox" checked={app.enabled} onChange={(e) => set({ enabled: e.target.checked })} />{t("admin.apps.enabled")}</label>
    <div className="bc-admin-actions">
      <button type="submit" className="bc-primary" disabled={!app.name.trim() || !app.blueIdClientId.trim() || !app.contentUrl.trim().startsWith("https://")}>
        {t("admin.policies.save")}</button>
      <button type="button" onClick={onCancel}>{t("admin.policies.cancel")}</button>
    </div>
  </form>;
}
