import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { outgoingWebhooksApi, type OutgoingWebhook } from "../../api/webhooks";

/**
 * A team's outgoing webhooks (T-211, docs/00 D50), in the team's management panel: everyone sees what can be @mentioned;
 * owners add one (name, description, HTTPS address; its key is shown once) or remove it.
 */
export function OutgoingWebhooksSection({ teamId, canManage }: { teamId: string; canManage: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["outgoing-webhooks", teamId];
  const hooks = useQuery({ queryKey: key, queryFn: () => outgoingWebhooksApi.list(teamId) });
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [url, setUrl] = useState("");
  const [created, setCreated] = useState<OutgoingWebhook | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => void work.then(() => queryClient.invalidateQueries({ queryKey: key }))
    .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  return (
    <section className="bc-team-outgoing" aria-label={t("outgoing.title")}>
      <h3>{t("outgoing.title")}</h3>
      <p>{t("outgoing.intro")}</p>
      <ul>{(hooks.data ?? []).map((hook) => <li key={hook.id}>
        <strong>@{hook.name}</strong>{hook.description && <> · {hook.description}</>}
        {canManage && <> <button type="button" onClick={() => { if (window.confirm(t("outgoing.confirmDelete", { name: hook.name }))) run(outgoingWebhooksApi.remove(teamId, hook.id)); }}>
          {t("webhooks.delete")}</button></>}
      </li>)}</ul>
      {hooks.data?.length === 0 && <p>{t("outgoing.none")}</p>}
      {canManage && <form onSubmit={(e) => {
        e.preventDefault();
        setError(null);
        run(outgoingWebhooksApi.create(teamId, name.trim(), description.trim() || null, url.trim())
          .then((hook) => { setCreated(hook); setName(""); setDescription(""); setUrl(""); }));
      }}>
        <label>{t("outgoing.name")}<input value={name} maxLength={40} onChange={(e) => setName(e.target.value)} /></label>
        <label>{t("outgoing.description")}<input value={description} maxLength={500} onChange={(e) => setDescription(e.target.value)} /></label>
        <label>{t("outgoing.url")}<input type="url" placeholder="https://" value={url} onChange={(e) => setUrl(e.target.value)} /></label>
        <button type="submit" disabled={!name.trim() || !url.trim().startsWith("https://")}>{t("outgoing.create")}</button>
      </form>}
      {created?.key && <div role="status">
        <p>{t("outgoing.keyOnce", { name: created.name })}</p>
        <input readOnly value={created.key} aria-label={t("outgoing.key")} onFocus={(e) => e.target.select()} />
      </div>}
      {error && <p role="alert">{error}</p>}
    </section>
  );
}
