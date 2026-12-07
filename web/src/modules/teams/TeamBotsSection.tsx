import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { botsApi } from "../../api/bots";

/** A team's bots (T-212, D91): everyone sees which can be @mentioned; owners add or remove one of the organisation's bots. */
export function TeamBotsSection({ teamId, canManage }: { teamId: string; canManage: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["team-bots", teamId];
  const installed = useQuery({ queryKey: key, queryFn: () => botsApi.teamBots(teamId) });
  const available = useQuery({ queryKey: ["bots", "available"], queryFn: botsApi.available, enabled: canManage });
  const [choice, setChoice] = useState("");
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => void work.then(() => queryClient.invalidateQueries({ queryKey: key }))
    .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  const addable = (available.data ?? []).filter((bot) => !(installed.data ?? []).some((item) => item.id === bot.id));
  return <section aria-label={t("bots.teamTitle")}>
    <h3>{t("bots.teamTitle")}</h3>
    <ul>{(installed.data ?? []).map((bot) => <li key={bot.id}>
      <strong>@{bot.name}</strong>{bot.description && <> · {bot.description}</>}
      {canManage && <> <button type="button" onClick={() => run(botsApi.uninstall(teamId, bot.id))}>{t("bots.remove")}</button></>}
    </li>)}</ul>
    {installed.data?.length === 0 && <p>{t("bots.none")}</p>}
    {canManage && addable.length > 0 && <form onSubmit={(e) => { e.preventDefault(); setError(null); run(botsApi.install(teamId, choice).then(() => setChoice(""))); }}>
      <select aria-label={t("bots.add")} value={choice} onChange={(e) => setChoice(e.target.value)}>
        <option value="">{t("bots.choose")}</option>
        {addable.map((bot) => <option key={bot.id} value={bot.id}>{bot.name}</option>)}
      </select>
      <button type="submit" disabled={!choice}>{t("bots.add")}</button>
    </form>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
