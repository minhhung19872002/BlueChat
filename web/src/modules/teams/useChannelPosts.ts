import { useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { useMemo } from "react";
import { api } from "../../api/client";
import type { ChannelPost } from "../../api/types";

/** The most the server gives at once. */
const PAGE = 50;
/** What the server shows of a post's replies in the channel's list, and the automatic updates it leaves out there. */
const LATEST_REPLIES = 2;
const AUTOMATIC = new Set([1, 3, 4]);

/** The channel's posts from the most recently active one down to the last loaded, without gaps; `more`: older ones exist. */
interface Loaded { posts: ChannelPost[]; more: boolean }

/** The server's order: last activity, then id. Both are fixed-form text in UTC, so they compare as text. */
const order = (post: Pick<ChannelPost, "lastActivityAt" | "postId">) => post.lastActivityAt + post.postId;
const newestFirst = (posts: ChannelPost[]) => [...posts].sort((a, b) => order(a) < order(b) ? 1 : -1);
/** Each post once, as in the first list that has it. */
const once = (...lists: ChannelPost[][]) => [...new Map(lists.flat().reverse().map((post) => [post.postId, post])).values()].reverse();

export const channelPostsKey = (teamId: string | undefined, channelId: string | undefined) => ["teams", teamId ?? "none", "channel", channelId ?? "none", "posts"] as const;

/**
 * A channel's posts, page by page (BUG-334). They are ordered by last activity, which moves a post to the top while someone reads further down:
 * each page therefore starts below the last loaded post, and the newest page is laid over what is loaded, so none is missed or shown twice.
 */
function loader(client: QueryClient, teamId: string, channelId: string) {
  const key = channelPostsKey(teamId, channelId);
  // One at a time: a page and a refresh that cross would each write what the other did not see.
  let last: Promise<unknown> = Promise.resolve();
  const inTurn = <T,>(work: () => Promise<T>): Promise<T> => {
    const next = last.then(work, work);
    last = next.catch(() => undefined);
    return next;
  };
  const changed = new Set<string>();
  let waiting: Promise<void> | null = null;

  return {
    /** Everything loaded so far, again: at least the newest page. */
    all: () => inTurn(async (): Promise<Loaded> => {
      const oldest = client.getQueryData<Loaded>(key)?.posts.at(-1);
      let posts: ChannelPost[] = [];
      for (;;) {
        const page = await api.channelPosts(teamId, channelId, posts.at(-1));
        posts = once(posts, page);
        if (page.length < PAGE) return { posts, more: false };
        if (!oldest || order(posts.at(-1)!) <= order(oldest)) return { posts, more: true };
      }
    }),

    older: () => inTurn(async () => {
      const had = client.getQueryData<Loaded>(key);
      if (!had?.more) return;
      const page = await api.channelPosts(teamId, channelId, had.posts.at(-1));
      client.setQueryData<Loaded>(key, { posts: once(had.posts, page), more: page.length === PAGE });
    }),

    /** A post changed, or one was added: the newest page, and that post when it is further down. */
    changed: (postId?: string): Promise<void> => {
      if (postId) changed.add(postId);
      waiting ??= inTurn(async () => {
        const ids = [...changed];
        changed.clear();
        waiting = null;
        const had = client.getQueryData<Loaded>(key);
        const page = had ? await api.channelPosts(teamId, channelId) : [];
        const before = new Map(had?.posts.map((post) => [post.postId, post.lastActivityAt]));
        if (page.length > 0 && page.length < PAGE) { client.setQueryData<Loaded>(key, { posts: page, more: false }); return; }
        // A post that has not moved joins the page to what is below it. Without one, more came than a page holds.
        if (!had || !page.some((post) => before.get(post.postId) === post.lastActivityAt)) { void client.invalidateQueries({ queryKey: key }); return; }
        const further = await Promise.all(ids.filter((id) => before.has(id) && !page.some((post) => post.postId === id))
          .map(async (id) => { const post = await api.channelPost(teamId, channelId, id);
            return { ...post, replies: post.replies.filter((reply) => !AUTOMATIC.has(reply.kind)).slice(-LATEST_REPLIES) }; }));
        client.setQueryData<Loaded>(key, { posts: newestFirst(once(page, further, had.posts)), more: had.more });
      }).catch(() => { void client.invalidateQueries({ queryKey: key }); });
      return waiting;
    },
  };
}

export function useChannelPosts(teamId: string | undefined, channelId: string | undefined) {
  const client = useQueryClient();
  const load = useMemo(() => teamId && channelId ? loader(client, teamId, channelId) : null, [client, teamId, channelId]);
  const query = useQuery({ queryKey: channelPostsKey(teamId, channelId), queryFn: () => load!.all(), enabled: load !== null });
  return { posts: query.data?.posts ?? [], more: query.data?.more ?? false, isLoading: query.isLoading, older: async () => load?.older(), changed: async (postId?: string) => load?.changed(postId) };
}
