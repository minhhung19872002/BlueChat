import { CloseOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { dateFormat } from "../../format";
import { PersonFace } from "../../presence/PersonPhoto";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { PinnedPost } from "../../api/types";

/**
 * "Open channel details" (T-737; Microsoft Support "Show channel info in Microsoft Teams", read 2026-12-19): the description, people (recent
 * contributors and members, "See all"), "only the three most recent pinned posts" with "Pinned" for all of them, and the team's and channel's
 * recent updates. A pinned post opens where it is.
 */
export function ChannelDetailsPanel({ teamId, channelId, channelName, onOpenPost, onSeeAllPeople, onClose }: {
  teamId: string;
  channelId: string;
  channelName: string;
  onOpenPost: (postId: string) => void;
  onSeeAllPeople: () => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const details = useQuery({ queryKey: ["teams", teamId, "channel", channelId, "details"], queryFn: () => api.channelDetails(teamId, channelId) });
  const [allPins, setAllPins] = useState(false);
  const pins = useQuery({ queryKey: ["teams", teamId, "channel", channelId, "pins"], queryFn: () => api.channelPins(teamId, channelId), enabled: allPins });
  const day = dateFormat(i18n.language, { dateStyle: "medium" });
  const pinItem = (post: PinnedPost) => <li key={post.postId}><button type="button" className="bc-channel-details-pin" onClick={() => onOpenPost(post.postId)}>
    <strong>{post.subject || post.authorName || ""}</strong><span>{post.text}</span></button></li>;
  const data = details.data;
  return <section className="bc-people-panel bc-team-panel bc-channel-details" aria-label={t("teams.channelDetailsOf", { name: channelName })}>
    <header><h2>{channelName}</h2><button type="button" className="bc-chat-more" aria-label={t("teams.closeChannelDetails")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    {details.isError && <p role="alert">{t("teams.channelDetailsFailed")}</p>}
    {data && <>
      {data.description && <section aria-label={t("teams.channelDescription")}><h3>{t("teams.channelDescription")}</h3><p>{data.description}</p></section>}
      <section aria-label={t("teams.detailsPeople")}>
        <h3>{t("teams.detailsPeople")} ({data.memberCount})</h3>
        {data.recentContributors.length > 0 && <><h4>{t("teams.recentContributors")}</h4>
          <ul>{data.recentContributors.map((person) => <li key={person.userId}><PersonFace userId={person.userId} name={person.displayName ?? ""} />{person.displayName}</li>)}</ul></>}
        <h4>{t("teams.channelMembersList")}</h4>
        <ul>{data.members.map((person) => <li key={person.userId}><PersonFace userId={person.userId} name={person.displayName ?? ""} />{person.displayName}</li>)}</ul>
        <button type="button" onClick={onSeeAllPeople}>{t("teams.seeAll")}</button>
      </section>
      <section aria-label={t("teams.pinnedPosts")}>
        <h3>{t("teams.pinnedPosts")}</h3>
        {data.pinnedCount === 0 ? <p>{t("teams.noPinnedPosts")}</p> : <ul>{(allPins ? pins.data?.posts ?? data.pinned : data.pinned).map(pinItem)}</ul>}
        {data.pinnedCount > data.pinned.length && !allPins && <button type="button" onClick={() => setAllPins(true)}>{t("teams.allPinned", { count: data.pinnedCount })}</button>}
      </section>
      <section aria-label={t("teams.channelUpdates")}>
        <h3>{t("teams.channelUpdates")}</h3>
        {data.updates.length === 0 ? <p>{t("teams.noChannelUpdates")}</p> : <ul>{data.updates.map((update) => <li key={`${update.kind}-${update.userId ?? ""}-${update.at}`}>
          {update.kind === "memberAdded" ? t("teams.updateMemberAdded", { name: update.displayName ?? "" }) : t("teams.updateChannelCreated")}{" "}
          <time dateTime={update.at}>{day.format(new Date(update.at))}</time>
        </li>)}</ul>}
      </section>
    </>}
  </section>;
}
