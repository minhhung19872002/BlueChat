import { CloseOutlined } from "@ant-design/icons";
import { useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { ChannelType, type Team } from "../../api/types";

export type ChannelSort = "recommended" | "az" | "za" | "activity";

/**
 * "See all channels" of a team (T-740; Microsoft Support "Choose channels to display in Microsoft Teams", read 2026-12-20): "choose the
 * channels you'd like to appear by selecting Show"; "Recommended channels are those recommended by team owners"; sorted "Recommended
 * first", "A-Z or Z-A", or "By activity". Team owners mark standard channels as recommended here. Selecting a channel opens it.
 */
export function AllChannelsPanel({ team, isOwner, onShow, onRecommend, onOpen, onClose }: {
  team: Team;
  isOwner: boolean;
  onShow: (channelId: string, show: boolean) => Promise<void>;
  onRecommend: (channelId: string, recommended: boolean) => Promise<void>;
  onOpen: (channelId: string) => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const [sort, setSort] = useState<ChannelSort>("recommended");
  const [busy, setBusy] = useState(false);
  const channels = useMemo(() => {
    const byName = (a: Team["channels"][number], b: Team["channels"][number]) => a.name.localeCompare(b.name, i18n.language);
    const list = [...team.channels];
    if (sort === "az") list.sort(byName);
    else if (sort === "za") list.sort((a, b) => byName(b, a));
    else if (sort === "activity") list.sort((a, b) => (b.lastActivityAt ?? "").localeCompare(a.lastActivityAt ?? "") || byName(a, b));
    else list.sort((a, b) => Number(Boolean(b.recommended)) - Number(Boolean(a.recommended)) || byName(a, b));
    return list;
  }, [team.channels, sort, i18n.language]);
  const run = (work: () => Promise<void>) => { setBusy(true); void work().finally(() => setBusy(false)); };
  return <section className="bc-people-panel bc-team-panel" aria-label={t("teams.allChannelsOf", { name: team.name })}>
    <header><h2>{t("teams.allChannelsOf", { name: team.name })}</h2>
      <button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    <label className="bc-team-toggle">{t("teams.sortChannels")}
      <select value={sort} onChange={(event) => setSort(event.target.value as ChannelSort)}>
        <option value="recommended">{t("teams.sortRecommended")}</option>
        <option value="az">{t("teams.sortAz")}</option>
        <option value="za">{t("teams.sortZa")}</option>
        <option value="activity">{t("teams.sortActivity")}</option>
      </select></label>
    <ul className="bc-people-members">{channels.map((channel) => <li key={channel.id} className="bc-team-member">
      <span><button type="button" className="bc-post-reply-link" onClick={() => onOpen(channel.id)}><strong>{channel.name}</strong></button>
        {channel.recommended && <small> {t("teams.recommendedBadge")}</small>}
        {channel.archived && <small> {t("teams.archivedChannel")}</small>}</span>
      {!channel.isGeneral && <button type="button" className="bc-chat-action" disabled={busy} aria-pressed={!channel.hidden}
        aria-label={t(channel.hidden ? "teams.showChannelNamed" : "teams.hideChannelNamed", { name: channel.name })}
        onClick={() => run(() => onShow(channel.id, Boolean(channel.hidden)))}>{t(channel.hidden ? "teams.showChannelShort" : "teams.hideChannelShort")}</button>}
      {isOwner && !team.archived && channel.type === ChannelType.Standard && !channel.isGeneral && <button type="button" className="bc-chat-action" disabled={busy}
        aria-pressed={Boolean(channel.recommended)} aria-label={t(channel.recommended ? "teams.unrecommendNamed" : "teams.recommendNamed", { name: channel.name })}
        onClick={() => run(() => onRecommend(channel.id, !channel.recommended))}>{t(channel.recommended ? "teams.unrecommend" : "teams.recommend")}</button>}
    </li>)}</ul>
  </section>;
}
