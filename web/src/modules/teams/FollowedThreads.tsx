import { useEffect, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { BellOutlined, DownOutlined, RightOutlined } from "@ant-design/icons";
import { api } from "../../api/client";
import type { FollowedPost, UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";

const KEY = ["me", "followed-posts"];
const FIRST = 8;

/**
 * The posts the person follows, above the teams (T-955). Microsoft Support "Follow threads in Microsoft Teams" (read 2026-12-24): "Go to
 * Followed threads … at the top of your list of chats and channels."; "threads with the most recent replies at the top"; "Threads with new
 * unread replies appear in bold."; "Filter Followed threads by unread only". The number on the Teams button counts these too (T-092).
 */
export function FollowedThreads({ onOpen }: { onOpen: (post: FollowedPost) => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const followed = useQuery({ queryKey: KEY, queryFn: api.followedPosts });
  const [open, setOpen] = useState(false);
  const [unreadOnly, setUnreadOnly] = useState(false);
  const [all, setAll] = useState(false);
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type === "activity.new" || event.type === "channel.read") void queryClient.invalidateQueries({ queryKey: KEY });
  }), [queryClient]);
  const posts = followed.data ?? [];
  if (posts.length === 0) return null;
  const unread = posts.filter((post) => post.unread > 0);
  const listed = unreadOnly ? unread : posts;
  const shown = all ? listed : listed.slice(0, FIRST);
  return <section className="bc-followed" aria-label={t("quickViews.view.followed")}>
    <button type="button" className={`bc-followed-heading${unread.length > 0 ? " is-unread" : ""}`} aria-expanded={open} onClick={() => setOpen(!open)}>
      {open ? <DownOutlined aria-hidden="true" /> : <RightOutlined aria-hidden="true" />}<BellOutlined aria-hidden="true" />{t("quickViews.view.followed")}
      {unread.length > 0 && <span className="bc-followed-count" role="img" aria-label={t("teams.followedUnread", { count: unread.length })}>{unread.length > 99 ? "99+" : unread.length}</span>}
    </button>
    {open && <>
      <label className="bc-followed-filter"><input type="checkbox" checked={unreadOnly} onChange={(event) => { setUnreadOnly(event.target.checked); setAll(false); }} />{t("teams.followedUnreadOnly")}</label>
      {shown.length === 0 ? <p className="bc-teams-status">{t("teams.followedAllRead")}</p> : <ul>{shown.map((post) => <li key={post.postId}>
        <button type="button" className={post.unread > 0 ? "is-unread" : undefined} onClick={() => onOpen(post)}>
          <span className="bc-followed-title">{post.subject || post.text}</span>
          <small>{post.channelName} · {post.teamName}{post.unread > 0 ? ` · ${t("quickViews.newReplies", { count: post.unread })}` : ""}</small></button></li>)}</ul>}
      {listed.length > shown.length && <button type="button" className="bc-channel-more" onClick={() => setAll(true)}>{t("teams.followedMore", { count: listed.length - shown.length })}</button>}
    </>}
  </section>;
}
