import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { ChannelAutoAdd } from "../../api/types";

/**
 * Who comes into a private or shared channel by themselves (T-1033; Microsoft 365 roadmap 577174 "Workflow to automatically add tag members to
 * relevant channels" and 573452 "Onboarding workflow for new team members", read 2026-12-28), set by the channel's owners.
 */
export function ChannelAutoAddSection({ teamId, channelId, tagged, onSaved }: { teamId: string; channelId: string;
  /** The organisation uses tags. */
  tagged: boolean; onSaved: () => Promise<void> }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["teams", teamId, "channel", channelId, "autoAdd"];
  const rule = useQuery({ queryKey: key, queryFn: () => api.channelAutoAdd(teamId, channelId) });
  const tags = useQuery({ queryKey: ["teams", teamId, "tags"], queryFn: () => api.teamTags(teamId), enabled: tagged });
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  if (!rule.data) return null;
  const now = rule.data;
  const save = (next: ChannelAutoAdd) => {
    setBusy(true);
    setFailed(false);
    void api.setChannelAutoAdd(teamId, channelId, next).then(async (saved) => { queryClient.setQueryData(key, saved); await onSaved(); })
      .catch(() => setFailed(true)).finally(() => setBusy(false));
  };
  return <fieldset className="bc-team-choice"><legend>{t("teams.autoAdd")}</legend>
    <label><input type="checkbox" checked={now.newMembers} disabled={busy} onChange={(event) => save({ ...now, newMembers: event.target.checked })} />{t("teams.autoAddNew")}</label>
    {(tags.data ?? []).map((tag) => <label key={tag.id}><input type="checkbox" checked={now.tagIds.includes(tag.id)} disabled={busy}
      onChange={(event) => save({ ...now, tagIds: event.target.checked ? [...now.tagIds, tag.id] : now.tagIds.filter((id) => id !== tag.id) })} />{t("teams.autoAddTag", { name: tag.name })}</label>)}
    <p className="bc-teams-status">{t("teams.autoAddHint")}</p>
    {failed && <p className="bc-composer-error" role="alert">{t("teams.autoAddFailed")}</p>}
  </fieldset>;
}
