import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { api } from "../../api/client";

/**
 * The channel card (T-739; Microsoft Support "View channel cards in Microsoft Teams", read 2026-12-20): "hover over the channel name";
 * "the channel name, its team name and whether the channel is public, private or shared"; "the number of members next to the channel type";
 * "Latest Activity"; "In this channel: View channel owners and members"; "About"; then notifications, "Get link to channel" and, for a
 * private or shared channel, "Leave channel".
 */
export function ChannelCard({ teamId, channelId, channelName, teamName, kind, lastActivityAt, onNotifications, onCopyLink, onLeave, onDetails }: {
  teamId: string;
  channelId: string;
  channelName: string;
  teamName: string;
  kind: "standard" | "private" | "shared";
  lastActivityAt?: string | null;
  onNotifications: () => void;
  onCopyLink: () => void;
  /** Present for a private or shared channel I may leave. */
  onLeave?: () => void;
  onDetails: () => void;
}) {
  const { t, i18n } = useTranslation();
  const details = useQuery({ queryKey: ["teams", teamId, "channel", channelId, "details"], queryFn: () => api.channelDetails(teamId, channelId) });
  const when = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const data = details.data;
  const owners = data?.members.filter((person) => person.owner) ?? [];
  const others = data?.members.filter((person) => !person.owner) ?? [];
  return <div className="bc-channel-card" role="dialog" aria-label={t("teams.channelCardOf", { name: channelName })}>
    <strong>{channelName}</strong>
    <p>{teamName} · {t(`teams.cardKind.${kind}`)}{data && ` · ${t("teams.memberCount", { count: data.memberCount })}`}</p>
    {lastActivityAt && <p>{t("teams.latestActivity")}: <time dateTime={lastActivityAt}>{when.format(new Date(lastActivityAt))}</time></p>}
    {data && <>
      {owners.length > 0 && <p>{t("teams.channelOwners")}: {owners.map((person) => person.displayName).join(", ")}</p>}
      {others.length > 0 && <p>{t("teams.channelMembersList")}: {others.map((person) => person.displayName).join(", ")}</p>}
      {data.description && <p>{t("teams.channelDescription")}: {data.description}</p>}
    </>}
    <div className="bc-channel-card-actions">
      <button type="button" onClick={onNotifications}>{t("teams.cardNotifications")}</button>
      <button type="button" onClick={onCopyLink}>{t("teams.cardCopyLink")}</button>
      <button type="button" onClick={onDetails}>{t("teams.cardDetails")}</button>
      {onLeave && <button type="button" onClick={onLeave}>{t("teams.leaveChannel")}</button>}
    </div>
  </div>;
}
