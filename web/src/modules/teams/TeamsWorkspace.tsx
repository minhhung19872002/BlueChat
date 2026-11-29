import { ArrowLeftOutlined, DownOutlined, RightOutlined, SearchOutlined, TeamOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import "./TeamsWorkspace.css";

export interface ChannelSummary { id: string; name: string }
export interface TeamSummary { id: string; name: string; channels: ChannelSummary[] }
export interface ChannelSelection { teamId: string; channelId: string }

interface TeamsWorkspaceProps {
  teams: TeamSummary[];
  selected: ChannelSelection | null;
  onSelect?: (selection: ChannelSelection) => void;
  unavailable?: boolean;
}

/** Groups and channels supplied by the caller; no local representation of server state. */
export function TeamsWorkspace({ teams, selected, onSelect, unavailable = false }: TeamsWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const [filter, setFilter] = useState("");
  const [collapsed, setCollapsed] = useState<Set<string>>(() => new Set());
  const [mobileDetail, setMobileDetail] = useState(Boolean(selected));
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const groups = teams.map((team) => {
    const teamMatches = team.name.toLocaleLowerCase(i18n.language).includes(query);
    return { ...team, channels: teamMatches ? team.channels : team.channels.filter((channel) => channel.name.toLocaleLowerCase(i18n.language).includes(query)), teamMatches };
  }).filter((team) => team.teamMatches || team.channels.length > 0);
  const selectedTeam = teams.find((team) => team.id === selected?.teamId);
  const selectedChannel = selectedTeam?.channels.find((channel) => channel.id === selected?.channelId);

  useEffect(() => { if (selected?.channelId) setMobileDetail(true); }, [selected?.teamId, selected?.channelId]);
  function toggle(teamId: string) {
    setCollapsed((previous) => { const next = new Set(previous); if (next.has(teamId)) next.delete(teamId); else next.add(teamId); return next; });
  }

  return (
    <div className={`bc-teams ${mobileDetail && selectedChannel ? "bc-teams-detail-open" : ""}`}>
      <aside className="bc-teams-list" aria-label={t("teams.listLabel")}>
        <span className="bc-teams-kicker">{t("teams.workspace")}</span><h1>{t("nav.teams")}</h1>
        {unavailable ? <p className="bc-teams-status">{t("teams.unavailable")}</p> : <>
          <label className="bc-teams-search"><SearchOutlined aria-hidden="true" /><span className="bc-teams-sr">{t("teams.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("teams.search")} /></label>
          <p className="bc-teams-section">{t("teams.groups")}</p>
          {groups.length === 0 ? <p className="bc-teams-status">{query ? t("teams.noResults") : t("empty.teams.title")}</p> : groups.map((team) => {
            const expanded = Boolean(query) || !collapsed.has(team.id);
            return <div key={team.id} className="bc-team-group">
              <button type="button" className="bc-team-heading" onClick={() => toggle(team.id)} disabled={Boolean(query)} aria-expanded={expanded}>
                {expanded ? <DownOutlined aria-hidden="true" /> : <RightOutlined aria-hidden="true" />}<span className="bc-team-avatar"><TeamOutlined aria-hidden="true" /></span><strong>{team.name}</strong>
              </button>
              {expanded && <ul className="bc-channel-list">{team.channels.map((channel) => <li key={channel.id}><button type="button" className={selected?.teamId === team.id && selected.channelId === channel.id ? "is-selected" : ""} aria-current={selected?.teamId === team.id && selected.channelId === channel.id ? "true" : undefined} onClick={() => { onSelect?.({ teamId: team.id, channelId: channel.id }); setMobileDetail(true); }}><span aria-hidden="true">#</span>{channel.name}</button></li>)}</ul>}
            </div>;
          })}
        </>}
      </aside>
      <section className="bc-teams-detail" aria-label={selectedChannel?.name ?? t("shell.content")}>
        {selectedTeam && selectedChannel ? <>
          <header className="bc-teams-detail-header"><button type="button" className="bc-teams-back" aria-label={t("teams.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button><span className="bc-team-avatar"><TeamOutlined aria-hidden="true" /></span><div><h2>{selectedChannel.name}</h2><p>{selectedTeam.name}</p></div></header>
          <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h3>{t("teams.channelUnavailableTitle")}</h3><p>{t("teams.channelUnavailableBody")}</p></div>
        </> : <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h2>{unavailable ? t("teams.unavailableTitle") : t("teams.selectTitle")}</h2><p>{unavailable ? t("teams.unavailable") : t("teams.selectBody")}</p></div>}
      </section>
    </div>
  );
}
