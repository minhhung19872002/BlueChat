import { useEffect, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { BellOutlined, DownOutlined, MoreOutlined, RightOutlined } from "@ant-design/icons";
import { TEAMS_BADGE_REFRESH } from "../../api/activityBadge";
import { api } from "../../api/client";
import { isFollowedActivity, type FollowedPost, type UserEvent } from "../../api/types";
import { popOutChannelPost } from "../../layout/popOut";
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
  // What can be done with one of them without opening it (T-972).
  const [menu, setMenu] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const change = async (action: () => Promise<unknown>) => {
    setMenu(null);
    setFailed(false);
    try {
      await action();
      window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
    } catch { setFailed(true); }
    await queryClient.invalidateQueries({ queryKey: KEY });
  };
  useEffect(() => onEvent((event: UserEvent) => {
    if (event.type === "post.followed.changed") window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
    if (event.type === "activity.new" || event.type === "channel.read" || event.type === "post.followed.changed" || isFollowedActivity(event)) void queryClient.invalidateQueries({ queryKey: KEY });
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
      {failed && <p role="alert" className="bc-teams-status">{t("teams.followedFailed")}</p>}
      {shown.length === 0 ? <p className="bc-teams-status">{t("teams.followedAllRead")}</p> : <ul>{shown.map((post) => <li key={post.postId}>
        <button type="button" className={post.unread > 0 ? "is-unread" : undefined} onClick={() => onOpen(post)}>
          <span className="bc-followed-title">{post.subject || post.text}</span>
          <small>{post.channelName} · {post.teamName}{post.unread > 0 ? ` · ${t("quickViews.newReplies", { count: post.unread })}` : ""}</small></button>
        <button type="button" className="bc-followed-more" aria-expanded={menu === post.postId} aria-label={t("teams.followedOptions", { post: post.subject || post.text })}
          onClick={() => setMenu(menu === post.postId ? null : post.postId)}><MoreOutlined aria-hidden="true" /></button>
        {menu === post.postId && <div className="bc-followed-actions" onKeyDown={(event) => { if (event.key === "Escape") setMenu(null); }}>
          {post.unread > 0 ? <button type="button" onClick={() => void change(() => api.markFollowedPost(post.postId, true))}>{t("activity.markRead")}</button>
            : post.hasReplies && <button type="button" onClick={() => void change(() => api.markFollowedPost(post.postId, false))}>{t("chat.markUnread")}</button>}
          <button type="button" onClick={() => { setMenu(null); popOutChannelPost(post.teamId, post.channelId, post.postId); }}>{t("posts.openInWindow")}</button>
          <button type="button" onClick={() => void change(() => api.followPost(post.teamId, post.channelId, post.postId, false))}>{t("discover.unfollow")}</button>
        </div>}</li>)}</ul>}
      {listed.length > shown.length && <button type="button" className="bc-channel-more" onClick={() => setAll(true)}>{t("teams.followedMore", { count: listed.length - shown.length })}</button>}
    </>}
  </section>;
}
