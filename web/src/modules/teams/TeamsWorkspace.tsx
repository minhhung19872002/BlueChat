import { ArrowLeftOutlined, DeleteOutlined, DownOutlined, EditOutlined, PlusOutlined, RightOutlined, SearchOutlined, SettingOutlined, TeamOutlined } from "@ant-design/icons";
import { useEffect, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import "./TeamsWorkspace.css";

export interface ChannelSummary { id: string; name: string; description?: string | null; isGeneral?: boolean }
/** `canEditChannels`/`canDeleteChannels`: what the user may do with this team's channels. */
export interface TeamSummary { id: string; name: string; channels: ChannelSummary[]; canEditChannels?: boolean; canDeleteChannels?: boolean; archived?: boolean }
export type TeamAction = "manage" | "addChannel";
export type ChannelAction = "edit" | "delete";
export interface ChannelSelection { teamId: string; channelId: string }

interface TeamsWorkspaceProps {
  teams: TeamSummary[];
  selected: ChannelSelection | null;
  onSelect?: (selection: ChannelSelection) => void;
  unavailable?: boolean;
  /** Buttons under the heading, such as creating or joining a team. */
  actions?: ReactNode;
  /** A form shown in place of the channel (create, join, manage). */
  panel?: ReactNode;
  onTeamAction?: (teamId: string, action: TeamAction) => void;
  onChannelAction?: (selection: ChannelSelection, action: ChannelAction) => void;
  /** What the selected channel shows (its posts); without it the channel shows that its content is not ready. */
  channelContent?: ReactNode;
}

/** Groups and channels supplied by the caller; no local representation of server state. */
export function TeamsWorkspace({ teams, selected, onSelect, unavailable = false, actions, panel, onTeamAction, onChannelAction, channelContent }: TeamsWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const [filter, setFilter] = useState("");
  const [collapsed, setCollapsed] = useState<Set<string>>(() => new Set());
  const [mobileDetail, setMobileDetail] = useState(Boolean(selected));
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const groups = teams.map((team) => {
    const teamMatches = team.name.toLocaleLowerCase(i18n.language).includes(query);
    return { ...team, channels: teamMatches ? team.channels : team.channels.filter((channel) => channel.name.toLocaleLowerCase(i18n.language).includes(query)), teamMatches };
  }).filter((team) => team.teamMatches || team.channels.length > 0);
  const active = groups.filter((team) => !team.archived);
  const archived = groups.filter((team) => team.archived);
  const selectedTeam = teams.find((team) => team.id === selected?.teamId);
  const selectedChannel = selectedTeam?.channels.find((channel) => channel.id === selected?.channelId);

  useEffect(() => { if (selected?.channelId) setMobileDetail(true); }, [selected?.teamId, selected?.channelId]);
  useEffect(() => { if (panel) setMobileDetail(true); }, [panel]);
  function toggle(teamId: string) {
    setCollapsed((previous) => { const next = new Set(previous); if (next.has(teamId)) next.delete(teamId); else next.add(teamId); return next; });
  }

  return (
    <div className={`bc-teams ${mobileDetail && (selectedChannel || panel) ? "bc-teams-detail-open" : ""}`}>
      <aside className="bc-teams-list" aria-label={t("teams.listLabel")}>
        <span className="bc-teams-kicker">{t("teams.workspace")}</span><h1>{t("nav.teams")}</h1>
        {!unavailable && actions && <div className="bc-teams-actions">{actions}</div>}
        {unavailable ? <p className="bc-teams-status">{t("teams.unavailable")}</p> : <>
          <label className="bc-teams-search"><SearchOutlined aria-hidden="true" /><span className="bc-teams-sr">{t("teams.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("teams.search")} /></label>
          <p className="bc-teams-section">{t("teams.groups")}</p>
          {groups.length === 0 ? <p className="bc-teams-status">{query ? t("teams.noResults") : t("empty.teams.title")}</p> : [...active, ...archived].map((team, index) => {
            const expanded = Boolean(query) || !collapsed.has(team.id);
            return <div key={team.id} className="bc-team-group">
              {team.archived && index === active.length && <p className="bc-teams-section">{t("teams.archivedSection")}</p>}
              <div className="bc-team-row">
                <button type="button" className="bc-team-heading" onClick={() => toggle(team.id)} disabled={Boolean(query)} aria-expanded={expanded}>
                  {expanded ? <DownOutlined aria-hidden="true" /> : <RightOutlined aria-hidden="true" />}<span className="bc-team-avatar"><TeamOutlined aria-hidden="true" /></span><strong>{team.name}</strong>{team.archived && <span className="bc-team-badge">{t("teams.archivedBadge")}</span>}
                </button>
                {onTeamAction && team.canEditChannels && <button type="button" className="bc-team-tool" aria-label={t("teams.addChannelTo", { name: team.name })} onClick={() => onTeamAction(team.id, "addChannel")}><PlusOutlined aria-hidden="true" /></button>}
                {onTeamAction && <button type="button" className="bc-team-tool" aria-label={t("teams.manage", { name: team.name })} onClick={() => onTeamAction(team.id, "manage")}><SettingOutlined aria-hidden="true" /></button>}
              </div>
              {expanded && <ul className="bc-channel-list">{team.channels.map((channel) => <li key={channel.id}><button type="button" className={selected?.teamId === team.id && selected.channelId === channel.id ? "is-selected" : ""} aria-current={selected?.teamId === team.id && selected.channelId === channel.id ? "true" : undefined} onClick={() => { onSelect?.({ teamId: team.id, channelId: channel.id }); setMobileDetail(true); }}><span aria-hidden="true">#</span>{channel.name}</button></li>)}</ul>}
            </div>;
          })}
        </>}
      </aside>
      <section className="bc-teams-detail" aria-label={selectedChannel?.name ?? t("shell.content")}>
        {panel ? <div className="bc-teams-panel"><button type="button" className="bc-teams-back" aria-label={t("teams.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button>{panel}</div>
        : selectedTeam && selectedChannel ? <>
          <header className="bc-teams-detail-header"><button type="button" className="bc-teams-back" aria-label={t("teams.back")} onClick={() => setMobileDetail(false)}><ArrowLeftOutlined aria-hidden="true" /></button><span className="bc-team-avatar"><TeamOutlined aria-hidden="true" /></span><div><h2>{selectedChannel.name}</h2><p>{selectedTeam.name}</p></div>
            {onChannelAction && selectedTeam.canEditChannels && <button type="button" className="bc-team-tool" aria-label={t("teams.editChannel", { name: selectedChannel.name })} onClick={() => onChannelAction({ teamId: selectedTeam.id, channelId: selectedChannel.id }, "edit")}><EditOutlined aria-hidden="true" /></button>}
            {onChannelAction && selectedTeam.canDeleteChannels && !selectedChannel.isGeneral && <button type="button" className="bc-team-tool" aria-label={t("teams.deleteChannel", { name: selectedChannel.name })} onClick={() => onChannelAction({ teamId: selectedTeam.id, channelId: selectedChannel.id }, "delete")}><DeleteOutlined aria-hidden="true" /></button>}
          </header>
          {selectedChannel.description && <p className="bc-teams-channel-about">{selectedChannel.description}</p>}
          {selectedTeam.archived && <p className="bc-teams-archived" role="status">{t("teams.archivedNotice")}</p>}
          {channelContent ?? <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h3>{t("teams.channelUnavailableTitle")}</h3><p>{t("teams.channelUnavailableBody")}</p></div>}
        </> : <div className="bc-teams-empty"><span className="bc-teams-empty-icon"><TeamOutlined aria-hidden="true" /></span><h2>{unavailable ? t("teams.unavailableTitle") : t("teams.selectTitle")}</h2><p>{unavailable ? t("teams.unavailable") : t("teams.selectBody")}</p></div>}
      </section>
    </div>
  );
}
