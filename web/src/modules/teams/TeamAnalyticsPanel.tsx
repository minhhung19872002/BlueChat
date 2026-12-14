import { CloseOutlined, LockOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { ChannelAnalytics, TeamAnalytics } from "../../api/types";

const PERIODS = [7, 30, 90] as const;

/**
 * Team analytics (T-593; Microsoft Support "View analytics for your teams in Microsoft Teams", read 2026-12-15): across my teams,
 * active people, guests, posts and replies per team; for one team, users, engagement and meetings, also per channel. Counted only
 * in the channels I read.
 */
export function TeamAnalyticsPanel({ teamId, onTeam, onClose }: {
  /** One team, or null for all my teams. */
  teamId: string | null;
  onTeam: (teamId: string | null) => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const [days, setDays] = useState<number>(30);
  const [channelId, setChannelId] = useState("");
  const across = useQuery({ queryKey: ["teams", "analytics", days], queryFn: () => api.teamsAnalytics(days), enabled: teamId === null });
  const one = useQuery({ queryKey: ["teams", teamId, "analytics", days], queryFn: () => api.teamAnalytics(teamId!, days), enabled: teamId !== null });
  const number = (value: number) => new Intl.NumberFormat(i18n.language).format(value);
  const title = teamId === null ? t("teams.analytics.across") : t("teams.analytics.title", { name: one.data?.name ?? "" });
  const failed = teamId === null ? across.isError : one.isError;
  return <section className="bc-people-panel bc-team-panel bc-team-analytics" aria-label={title}>
    <header><h2>{title}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    <label className="bc-team-analytics-period">{t("teams.analytics.period")}
      <select value={days} onChange={(event) => setDays(Number(event.target.value))}>
        {PERIODS.map((value) => <option key={value} value={value}>{t("teams.analytics.lastDays", { count: value })}</option>)}
      </select>
    </label>
    {failed && <p role="alert">{t("teams.analytics.failed")}</p>}
    {teamId === null
      ? across.data && (across.data.length === 0 ? <p>{t("teams.analytics.none")}</p> : <table className="bc-team-analytics-table">
        <thead><tr><th scope="col">{t("teams.analytics.team")}</th><th scope="col">{t("teams.analytics.people")}</th>
          <th scope="col">{t("teams.analytics.activeUsers")}</th><th scope="col">{t("teams.analytics.activeGuests")}</th>
          <th scope="col">{t("teams.analytics.posts")}</th><th scope="col">{t("teams.analytics.replies")}</th></tr></thead>
        <tbody>{across.data.map((row) => <tr key={row.teamId}>
          <th scope="row"><button type="button" className="bc-chat-action" onClick={() => onTeam(row.teamId)}>
            {row.private && <LockOutlined aria-label={t("teams.analytics.private")} />} {row.name}</button></th>
          <td>{number(row.people)}</td><td>{number(row.activeUsers)}</td><td>{number(row.activeGuests)}</td><td>{number(row.posts)}</td><td>{number(row.replies)}</td>
        </tr>)}</tbody>
      </table>)
      : one.data && <TeamFigures data={one.data} channelId={channelId} onChannel={setChannelId} number={number} />}
    {teamId !== null && <button type="button" className="bc-chat-action" onClick={() => onTeam(null)}>{t("teams.analytics.acrossLink")}</button>}
  </section>;
}

function TeamFigures({ data, channelId, onChannel, number }: { data: TeamAnalytics; channelId: string; onChannel: (id: string) => void;
  number: (value: number) => string }) {
  const { t } = useTranslation();
  const channel: ChannelAnalytics | undefined = data.channels.find((c) => c.channelId === channelId);
  const shown = channel ?? data;
  const figures: [string, number][] = [
    ["users", shown.users], ["activeUsers", shown.activeUsers], ...(channel ? [] : [["activeGuests", data.activeGuests] as [string, number]]),
    ["posts", shown.posts], ["replies", shown.replies], ["mentions", shown.mentions], ["reactions", shown.reactions], ["meetings", shown.meetings],
  ];
  return <>
    <label className="bc-team-analytics-period">{t("teams.analytics.channel")}
      <select value={channel ? channelId : ""} onChange={(event) => onChannel(event.target.value)}>
        <option value="">{t("teams.analytics.allChannels")}</option>
        {data.channels.map((c) => <option key={c.channelId} value={c.channelId}>{c.name}</option>)}
      </select>
    </label>
    <dl className="bc-team-analytics-figures">
      {figures.map(([key, value]) => <div key={key}><dt>{t(`teams.analytics.${key}`)}</dt><dd>{number(value)}</dd></div>)}
    </dl>
  </>;
}
