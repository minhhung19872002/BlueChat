import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { botsApi, type BotAdmin, type BotInput } from "../../api/bots";

const EMPTY: BotInput = { name: "", description: null, blueIdClientId: "", endpoint: "https://", enabled: true };

/**
 * The organisation's bots (T-212, docs/00 D91): a BlueID client (its application token with the role Chat.Bot calls the Bot API) and the
 * https endpoint activities are sent to, signed with a key shown once.
 */
export function BotsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const bots = useQuery({ queryKey: ["admin-bots"], queryFn: botsApi.list });
  const [editing, setEditing] = useState<BotAdmin | "new" | null>(null);
  const [form, setForm] = useState<BotInput>(EMPTY);
  const [key, setKey] = useState<{ name: string; key: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<BotAdmin | boolean>) => {
    setError(null);
    return work.then((result) => {
      if (typeof result === "object" && result.key) setKey({ name: result.name, key: result.key });
      return queryClient.invalidateQueries({ queryKey: ["admin-bots"] });
    }).catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const open = (bot: BotAdmin | "new") => {
    setEditing(bot);
    setForm(bot === "new" ? EMPTY : { name: bot.name, description: bot.description, blueIdClientId: bot.blueIdClientId, endpoint: bot.endpoint, enabled: bot.enabled });
  };
  const set = (change: Partial<BotInput>) => setForm((current) => ({ ...current, ...change }));
  return <section className="bc-admin-section" aria-label={t("admin.bots.title")}>
    <h2>{t("admin.bots.title")}</h2>
    <p className="bc-admin-hint">{t("admin.bots.hint")}</p>
    {error && <p role="alert">{error}</p>}
    {key && <p role="status">{t("admin.bots.keyOnce", { name: key.name })} <code>{key.key}</code></p>}
    <ul className="bc-admin-list">
      {(bots.data ?? []).map((bot) => <li key={bot.id}>
        <strong>{bot.name}</strong>{!bot.enabled && <span className="bc-admin-badge">{t("admin.apps.off")}</span>}
        <span> · {bot.blueIdClientId} · {bot.endpoint}</span>
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => open(bot)}>{t("admin.policies.edit")}</button>
          <button type="button" onClick={() => void run(botsApi.renewKey(bot.id)).catch(() => undefined)}>{t("admin.bots.renewKey")}</button>
          <button type="button" onClick={() => { if (window.confirm(t("admin.bots.confirmDelete", { name: bot.name }))) void run(botsApi.remove(bot.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {bots.data?.length === 0 && <p>{t("admin.bots.none")}</p>}
    {canEdit && editing === null && <button type="button" onClick={() => open("new")}>{t("admin.bots.new")}</button>}
    {editing !== null && <form className="bc-admin-form" aria-label={t("admin.bots.editor")} onSubmit={(event) => {
      event.preventDefault();
      const bot = { ...form, name: form.name.trim(), description: form.description?.trim() || null, blueIdClientId: form.blueIdClientId.trim(), endpoint: form.endpoint.trim() };
      void run(editing === "new" ? botsApi.create(bot) : botsApi.update(editing.id, bot)).then(() => setEditing(null)).catch(() => undefined);
    }}>
      <label>{t("admin.apps.name")}<input value={form.name} maxLength={40} onChange={(e) => set({ name: e.target.value })} /></label>
      <label>{t("admin.apps.description")}<input value={form.description ?? ""} maxLength={500} onChange={(e) => set({ description: e.target.value })} /></label>
      <label>{t("admin.apps.clientId")}<input value={form.blueIdClientId} maxLength={100} onChange={(e) => set({ blueIdClientId: e.target.value })} /></label>
      <label>{t("admin.bots.endpoint")}<input type="url" value={form.endpoint} onChange={(e) => set({ endpoint: e.target.value })} /></label>
      <label><input type="checkbox" checked={form.enabled} onChange={(e) => set({ enabled: e.target.checked })} />{t("admin.apps.enabled")}</label>
      <div className="bc-admin-actions">
        <button type="submit" className="bc-primary" disabled={!form.name.trim() || !form.blueIdClientId.trim() || !form.endpoint.trim().startsWith("https://")}>
          {t("admin.policies.save")}</button>
        <button type="button" onClick={() => setEditing(null)}>{t("admin.policies.cancel")}</button>
      </div>
    </form>}
  </section>;
}
