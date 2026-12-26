import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { ApiError } from "../../api/client";
import { webhooksApi, type IncomingWebhook, type WebhookTarget } from "../../api/webhooks";
import "../calendar/CalendarWorkspace.css";
import "./WorkflowsDialog.css";

/**
 * My incoming webhooks into one chat or channel (T-210, docs/00 D48): create one (its secret URL is shown once, to copy),
 * turn it off or on, delete it. Apps post text or Adaptive Cards to the URL; messages show as mine "via" the webhook.
 */
export function WebhooksDialog({ target, onClose }: { target: WebhookTarget; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["webhooks", target];
  const hooks = useQuery({ queryKey: key, queryFn: () => webhooksApi.mine(target) });
  const [name, setName] = useState("");
  const [created, setCreated] = useState<IncomingWebhook | null>(null);
  const [error, setError] = useState<string | null>(null);
  const when = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const run = (work: Promise<unknown>) => void work.then(() => queryClient.invalidateQueries({ queryKey: key }))
    .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  return (
    <div className="bc-meeting-dialog bc-workflows" role="dialog" aria-label={t("webhooks.title")}>
      <h2>{t("webhooks.title")}</h2>
      <p>{t("webhooks.intro")}</p>
      <form className="bc-workflow-form" onSubmit={(e) => {
        e.preventDefault();
        setError(null);
        run(webhooksApi.create(name.trim(), target).then((hook) => { setCreated(hook); setName(""); }));
      }}>
        <label>{t("webhooks.name")}<input value={name} maxLength={80} onChange={(e) => setName(e.target.value)} /></label>
        <div className="bc-workflow-actions"><button type="submit" className="bc-primary" disabled={!name.trim()}>{t("webhooks.create")}</button></div>
      </form>
      {created?.url && <section className="bc-workflow-form" role="status" aria-label={t("webhooks.urlTitle")}>
        <p>{t("webhooks.urlOnce")}</p>
        <input readOnly value={created.url} aria-label={t("webhooks.urlTitle")} onFocus={(e) => e.target.select()} />
        <div className="bc-workflow-actions"><button type="button" onClick={() => void navigator.clipboard?.writeText(created.url!)}>{t("webhooks.copy")}</button></div>
      </section>}
      {error && <p role="alert">{error}</p>}
      <ul className="bc-workflow-list">
        {(hooks.data ?? []).map((hook) => <li key={hook.id}>
          <p><strong>{hook.name}</strong> · {hook.enabled ? t("webhooks.on") : t("webhooks.off")}
          {hook.lastUsedAt && <> · {t("webhooks.lastUsed", { when: when.format(new Date(hook.lastUsedAt)) })}</>}</p>
          <div className="bc-workflow-actions"><button type="button" onClick={() => run(webhooksApi.setEnabled(hook.id, !hook.enabled))}>{t(hook.enabled ? "webhooks.turnOff" : "webhooks.turnOn")}</button>
          <button type="button" onClick={() => { if (window.confirm(t("webhooks.confirmDelete", { name: hook.name }))) run(webhooksApi.remove(hook.id)); }}>
            {t("webhooks.delete")}</button></div>
        </li>)}
      </ul>
      {hooks.data?.length === 0 && <p>{t("webhooks.none")}</p>}
      <div className="bc-meeting-actions"><button type="button" className="bc-primary" onClick={onClose}>{t("call.dismiss")}</button></div>
    </div>
  );
}
