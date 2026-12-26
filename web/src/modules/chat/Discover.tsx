import { CloseOutlined, MoreOutlined, SettingOutlined } from "@ant-design/icons";
import { useInfiniteQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { dateFormat } from "../../format";
import { api } from "../../api/client";
import { intoView } from "./intoView";
import type { DiscoverPost, UserSettings } from "../../api/types";
import { useSession } from "../../store/session";

/** Names of what was hidden, kept on this device so the list of hidden things can say what each one is. */
const LABELS_KEY = "bc.discover.labels";
const PAGE = 20;
type Hidden = "discoverHiddenPosts" | "discoverHiddenPeople" | "discoverHiddenChannels";

function labels(): Record<string, string> {
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(LABELS_KEY) ?? "{}");
    return kept && typeof kept === "object" ? kept as Record<string, string> : {};
  } catch {
    return {};
  }
}

/**
 * The Discover quick view (T-840; Microsoft Support "First things to know about Teams Discover Feed", read 2026-12-21: "a personalized,
 * scrollable feed of Teams channel content"; "select Discover under Quick views"; "You can like, comment, or share posts from the Discover
 * Feed just like any other channel post"; "choose not to show the specific post again, or not to show posts from a person or channel";
 * "To see the types of posts you're hiding or to unhide posts, select Settings"; "Select the X next to the posts you'd like to unhide";
 * "You're all caught up."; MC1181659: "a new Follow thread option on posts in the Discover feed").
 */
export function DiscoverPanel() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const settings: Partial<UserSettings> = useSession((state) => state.settings) ?? {};
  const setSettings = useSession((state) => state.setSettings);
  const [menu, setMenu] = useState<string | null>(null);
  const [managing, setManaging] = useState(false);
  const [following, setFollowing] = useState<Record<string, boolean>>({});
  const feed = useInfiniteQuery({
    queryKey: ["me", "discover"],
    queryFn: ({ pageParam }) => api.discover(pageParam, PAGE),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.length < PAGE ? undefined : last[last.length - 1]!.lastActivityAt,
  });
  const posts = (feed.data?.pages ?? []).flat();
  const save = (key: Hidden, list: string[], label?: { id: string; name: string }) => {
    if (label) localStorage.setItem(LABELS_KEY, JSON.stringify({ ...labels(), [label.id]: label.name }));
    const next = { ...settings, [key]: list } as UserSettings;
    setSettings(next);
    void api.saveSettings(next).then((saved) => { setSettings(saved); void queryClient.invalidateQueries({ queryKey: ["me", "discover"] }); }).catch(() => undefined);
  };
  const hide = (key: Hidden, id: string, name: string) => {
    setMenu(null);
    const list = settings[key] ?? [];
    if (!list.includes(id)) save(key, [...list, id], { id, name });
  };
  const open = (post: DiscoverPost) => navigate(`/teams?team=${post.teamId}&channel=${post.channelId}&post=${post.postId}`);
  const follow = (post: DiscoverPost) => {
    const next = !(following[post.postId] ?? post.following);
    setFollowing((map) => ({ ...map, [post.postId]: next }));
    void api.followPost(post.teamId, post.channelId, post.postId, next)
      .then(() => queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] }))
      .catch(() => setFollowing((map) => ({ ...map, [post.postId]: !next })));
  };
  const when = (at: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(at));
  const names = labels();
  const hiddenRows = (["discoverHiddenPosts", "discoverHiddenPeople", "discoverHiddenChannels"] as const).flatMap((key) =>
    (settings[key] ?? []).map((id) => ({ key, id, name: names[id] ?? t("discover.unknown") })));

  return <div className="bc-chat-saved bc-discover" aria-label={t("quickViews.view.discover")}>
    <div className="bc-discover-head">
      <strong>{t("quickViews.view.discover")}</strong>
      <button type="button" className="bc-chat-action" aria-label={t("discover.settings")} aria-expanded={managing}
        onClick={() => setManaging((v) => !v)}><SettingOutlined aria-hidden="true" /></button>
    </div>
    {managing && <div className="bc-discover-hidden" role="group" aria-label={t("discover.settings")}>
      {hiddenRows.length === 0 ? <p className="bc-chat-status">{t("discover.nothingHidden")}</p> : <ul>
        {hiddenRows.map((row) => <li key={`${row.key}-${row.id}`}>
          <span>{t(`discover.kind.${row.key}`, { name: row.name })}</span>
          <button type="button" className="bc-chat-action" aria-label={t("discover.unhide", { name: row.name })}
            onClick={() => save(row.key, (settings[row.key] ?? []).filter((id) => id !== row.id))}><CloseOutlined aria-hidden="true" /></button>
        </li>)}
      </ul>}
    </div>}
    {feed.isLoading ? <p className="bc-chat-status">{t("app.loading")}</p> : <>
      {posts.map((post) => {
        const followed = following[post.postId] ?? post.following;
        const title = post.subject || post.text;
        return <article key={post.postId} className="bc-discover-post" aria-label={title}>
          <header>
            <strong>{post.authorName}</strong>
            <span>{post.channelName} · {post.teamName} · {when(post.lastActivityAt)}</span>
            <button type="button" className="bc-chat-action" aria-label={t("discover.more", { name: title })} aria-haspopup="menu"
              aria-expanded={menu === post.postId} onClick={() => setMenu((m) => m === post.postId ? null : post.postId)}><MoreOutlined aria-hidden="true" /></button>
          </header>
          {menu === post.postId && <div ref={intoView} className="bc-chat-menu" role="menu">
            <button type="button" role="menuitem" onClick={() => hide("discoverHiddenPosts", post.postId, title)}>{t("discover.hidePost")}</button>
            <button type="button" role="menuitem" onClick={() => hide("discoverHiddenPeople", post.authorId, post.authorName)}>
              {t("discover.hidePerson", { name: post.authorName })}</button>
            <button type="button" role="menuitem" onClick={() => hide("discoverHiddenChannels", post.channelId, post.channelName)}>
              {t("discover.hideChannel", { name: post.channelName })}</button>
          </div>}
          {post.subject && <h3>{post.subject}</h3>}
          <p>{post.text}</p>
          <footer>
            <span>{t("discover.replies", { count: post.replies })}</span>
            <button type="button" onClick={() => open(post)}>{t("discover.open")}</button>
            <button type="button" aria-pressed={followed} onClick={() => follow(post)}>{t(followed ? "discover.unfollow" : "discover.follow")}</button>
          </footer>
        </article>;
      })}
      {feed.hasNextPage ? <button type="button" className="bc-chat-jump" disabled={feed.isFetchingNextPage} onClick={() => void feed.fetchNextPage()}>
        {t("discover.more_posts")}</button> : <p className="bc-chat-status">{t("discover.caughtUp")}</p>}
    </>}
  </div>;
}
