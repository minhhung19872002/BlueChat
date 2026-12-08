import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Typography } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { appsApi, type AppSubmission, type AppSubmissionInput } from "../../api/apps";

const EMPTY: AppSubmissionInput = { appId: null, name: "", description: null, blueIdClientId: "", contentUrl: "https://", validDomains: [] };

/**
 * The custom apps the person sent for the organisation's approval (T-214, docs/00 D87), with what became of each, and the form to
 * send a new one or an update of one already published. Shown when the app setup policy lets them upload custom apps.
 */
export function MyAppSubmissions() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const mine = useQuery({ queryKey: ["app-submissions"], queryFn: appsApi.mySubmissions });
  const [editing, setEditing] = useState<AppSubmissionInput | null>(null);
  const [error, setError] = useState<string | null>(null);
  const send = (app: AppSubmissionInput) => {
    setError(null);
    return appsApi.submit(app)
      .then(() => queryClient.invalidateQueries({ queryKey: ["app-submissions"] }))
      .then(() => setEditing(null))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  const update = (s: AppSubmission): AppSubmissionInput => ({ appId: s.appId, name: s.name, description: s.description,
    blueIdClientId: s.blueIdClientId, contentUrl: s.contentUrl, validDomains: s.validDomains });
  const items = mine.data ?? [];
  return <article className="bc-apps-detail" aria-label={t("apps.custom.title")}>
    <Typography.Title level={2}>{t("apps.custom.title")}</Typography.Title>
    <Typography.Paragraph type="secondary">{t("apps.custom.hint")}</Typography.Paragraph>
    {error && <Typography.Paragraph role="alert" type="danger">{error}</Typography.Paragraph>}
    {items.length === 0 && <Typography.Paragraph>{t("apps.custom.none")}</Typography.Paragraph>}
    <ul className="bc-apps-submissions">
      {items.map((s) => <li key={s.id}>
        <strong>{s.name}</strong> <span className={`bc-apps-status bc-apps-status-${s.status.toLowerCase()}`}>{t(`apps.custom.status.${s.status}`)}</span>
        {s.appId && s.status === "Pending" && <span> · {t("apps.custom.isUpdate")}</span>}
        <div className="bc-apps-submission-url">{s.contentUrl}</div>
        {s.reason && <div>{t("apps.custom.reason", { reason: s.reason })}</div>}
        {s.status === "Published" && editing === null && <button type="button" onClick={() => setEditing(update(s))}>{t("apps.custom.sendUpdate")}</button>}
      </li>)}
    </ul>
    {editing === null
      ? <button type="button" className="bc-primary" onClick={() => setEditing(EMPTY)}>{t("apps.custom.new")}</button>
      : <SubmissionForm key={editing.appId ?? "new"} initial={editing} onSend={send} onCancel={() => setEditing(null)} />}
  </article>;
}

function SubmissionForm({ initial, onSend, onCancel }: { initial: AppSubmissionInput; onSend: (app: AppSubmissionInput) => Promise<unknown>;
  onCancel: () => void }) {
  const { t } = useTranslation();
  const [app, setApp] = useState(initial);
  const [domains, setDomains] = useState(initial.validDomains.join("\n"));
  const set = (change: Partial<AppSubmissionInput>) => setApp((current) => ({ ...current, ...change }));
  return <form className="bc-apps-form" aria-label={initial.appId ? t("apps.custom.sendUpdate") : t("apps.custom.new")} onSubmit={(event) => {
    event.preventDefault();
    void onSend({ ...app, name: app.name.trim(), description: app.description?.trim() || null, blueIdClientId: app.blueIdClientId.trim(),
      contentUrl: app.contentUrl.trim(), validDomains: domains.split(/\s+/).map((d) => d.trim().toLowerCase()).filter(Boolean) });
  }}>
    <label>{t("admin.apps.name")}<input value={app.name} maxLength={64} onChange={(e) => set({ name: e.target.value })} /></label>
    <label>{t("admin.apps.description")}<input value={app.description ?? ""} maxLength={500} onChange={(e) => set({ description: e.target.value })} /></label>
    <label>{t("admin.apps.clientId")}<input value={app.blueIdClientId} maxLength={100} onChange={(e) => set({ blueIdClientId: e.target.value })} /></label>
    <label>{t("admin.apps.contentUrl")}<input type="url" value={app.contentUrl} onChange={(e) => set({ contentUrl: e.target.value })} /></label>
    <label>{t("admin.apps.validDomains")}<textarea value={domains} rows={3} placeholder="*.example.com" onChange={(e) => setDomains(e.target.value)} /></label>
    <div className="bc-apps-form-actions">
      <button type="submit" className="bc-primary" disabled={!app.name.trim() || !app.blueIdClientId.trim() || !app.contentUrl.trim().startsWith("https://")}>
        {t("apps.custom.send")}</button>
      <button type="button" onClick={onCancel}>{t("admin.policies.cancel")}</button>
    </div>
  </form>;
}
