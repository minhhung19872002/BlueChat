import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Card } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { TeamChannel } from "../../api/types";

type Notifications = NonNullable<TeamChannel["notifications"]>;
type Level = "all" | "mentions" | "mute";

/** What a channel nobody changed notifies (as the channel's own panel shows it, T-082). */
const DEFAULTS: Notifications = { newPosts: false, banner: true, includeThreadReplies: false, muted: false, tagMentions: true, followNewPosts: false };

export const levelOf = (n: Notifications): Level => n.muted ? "mute" : n.newPosts ? "all" : "mentions";

/** A channel whose notifications someone changed from the defaults. */
export const isCustomised = (n: TeamChannel["notifications"]) => n != null
  && (n.newPosts !== DEFAULTS.newPosts || n.banner !== DEFAULTS.banner || n.includeThreadReplies !== DEFAULTS.includeThreadReplies
    || (n.muted ?? false) !== DEFAULTS.muted || (n.tagMentions ?? true) !== DEFAULTS.tagMentions || (n.followNewPosts ?? false) !== DEFAULTS.followNewPosts);

/**
 * All my channels' notifications in one place (T-828; Message Center MC1466307, updated 2026-11-03: "Settings > Notifications and activity >
 * Manage channel notifications", "organized in a team-to-channel hierarchy", "filter channels to identify those with customized notification
 * settings", "review and update notification preferences for individual channels from a single location"). Each channel keeps its own
 * panel for the finer choices (T-524); here is its level.
 */
export function ChannelNotificationsCard() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const teams = useQuery({ queryKey: ["teams"], queryFn: api.teams });
  const [onlyCustomised, setOnlyCustomised] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const choose = async (teamId: string, channelId: string, level: Level) => {
    setBusy(channelId);
    setFailed(false);
    try {
      await api.setChannelNotifications(teamId, channelId, level === "mute" ? { muted: true } : { notifyNewPosts: level === "all", muted: false });
      await queryClient.invalidateQueries({ queryKey: ["teams"] });
    } catch {
      setFailed(true);
    } finally {
      setBusy(null);
    }
  };
  const shown = (teams.data ?? []).map((team) => ({ team, channels: team.channels.filter((c) => !c.archived && (!onlyCustomised || isCustomised(c.notifications))) }))
    .filter((group) => group.channels.length > 0);
  return <Card id="channel-notifications" title={<h2 className="bc-card-title">{t("settings.channelNotify.title")}</h2>}>
    <label><input type="checkbox" checked={onlyCustomised} onChange={(e) => setOnlyCustomised(e.target.checked)} />{" "}{t("settings.channelNotify.onlyCustomised")}</label>
    {teams.isLoading ? <p role="status">{t("app.loading")}</p>
      : shown.length === 0 ? <p>{t(onlyCustomised ? "settings.channelNotify.noneCustomised" : "settings.channelNotify.none")}</p>
      : shown.map(({ team, channels }) => <section key={team.id} className="bc-channel-notify-team" aria-label={team.name}>
        <h3>{team.name}</h3>
        <ul>{channels.map((channel) => {
          const value = levelOf(channel.notifications ?? DEFAULTS);
          return <li key={channel.id}><label>{channel.name}{isCustomised(channel.notifications) ? ` · ${t("settings.channelNotify.customised")}` : ""}{" "}
            <select value={value} disabled={busy === channel.id} aria-label={t("settings.channelNotify.levelOf", { name: channel.name })}
              onChange={(e) => void choose(team.id, channel.id, e.target.value as Level)}>
              {(["all", "mentions", "mute"] as const).map((level) => <option key={level} value={level}>{t(`settings.channelNotify.level_${level}`)}</option>)}
            </select></label></li>;
        })}</ul>
      </section>)}
    {failed && <p role="alert">{t("settings.channelNotify.failed")}</p>}
  </Card>;
}
