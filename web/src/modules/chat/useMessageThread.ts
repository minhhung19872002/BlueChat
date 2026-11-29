import { useInfiniteQuery, useQueryClient, type InfiniteData } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useRef } from "react";
import { api } from "../../api/client";
import type { ChatMessage, MessagePage } from "../../api/types";

/** Messages before `before` (newest first page) or after `after` (newer pages after a jump). */
export interface PageParam { before?: number; after?: number }

const PAGE = 50;
const LATEST = Number.MAX_SAFE_INTEGER;

export const threadKey = (conversationId: string | null, anchor: number | null) =>
  ["chat", conversationId ?? "none", "messages", anchor ?? "latest"] as const;

/**
 * The visible window of one chat. Pages are kept newest first: "next" pages are older, "previous" pages are newer.
 * Without an anchor the first page is the newest one; with an anchor (a search hit or the first unread message) the
 * first page ends just after it and newer pages load on request.
 *
 * Realtime events never refetch the window (a refetched newest page would slide and leave a hole before the next
 * page). Instead `catchUp` asks the server for every change after the last change number this client holds and merges
 * them by id, which also repairs anything missed while offline.
 */
export function useMessageThread(conversationId: string | null, anchor: number | null) {
  const queryClient = useQueryClient();
  const key = useMemo(() => threadKey(conversationId, anchor), [conversationId, anchor]);
  const cursor = useRef(0);
  const catching = useRef<Promise<void> | null>(null);

  const query = useInfiniteQuery({
    queryKey: key,
    enabled: conversationId !== null,
    initialPageParam: (anchor ? { before: anchor + Math.floor(PAGE / 2) + 1 } : { before: LATEST }) as PageParam,
    queryFn: ({ pageParam }) => api.messages(conversationId!, { ...pageParam, limit: PAGE }),
    getNextPageParam: (oldest: MessagePage, _pages, param: PageParam) =>
      param.before !== undefined && oldest.hasMore && oldest.messages.length > 0 ? { before: oldest.messages[0]!.sequence } : undefined,
    getPreviousPageParam: (newest: MessagePage, _pages, param: PageParam) => {
      const last = newest.messages.at(-1)?.sequence ?? param.after ?? 0;
      return last < newest.newestSequence ? { after: last } : undefined;
    },
    staleTime: Infinity,
  });

  useEffect(() => { cursor.current = 0; }, [conversationId, anchor]);
  const firstCursor = query.data?.pages[0]?.changeCursor;
  useEffect(() => {
    if (firstCursor !== undefined && cursor.current === 0) cursor.current = firstCursor;
  }, [firstCursor]);

  /** Replaces known messages with newer versions and appends new ones when the window reaches the newest message. */
  const merge = useCallback((incoming: ChatMessage[]) => {
    if (incoming.length === 0) return;
    queryClient.setQueryData<InfiniteData<MessagePage, PageParam>>(key, (data) => {
      if (!data || data.pages.length === 0) return data;
      // The same message can arrive twice in one batch (an event and a catch-up); keep its newest change.
      const byId = new Map<string, ChatMessage>();
      for (const message of incoming) {
        const seen = byId.get(message.id);
        if (!seen || seen.changeSequence < message.changeSequence) byId.set(message.id, message);
      }
      const known = new Set<string>();
      const pages = data.pages.map((page) => ({
        ...page,
        messages: page.messages.map((message) => {
          known.add(message.id);
          const next = byId.get(message.id);
          return next && next.changeSequence >= message.changeSequence ? next : message;
        }),
      }));
      const newest = pages[0]!;
      const lastShown = newest.messages.at(-1)?.sequence ?? 0;
      const atNewest = lastShown >= newest.newestSequence;
      const fresh = [...byId.values()].filter((message) => !known.has(message.id) && message.sequence > lastShown).sort((a, b) => a.sequence - b.sequence);
      if (fresh.length > 0) {
        const top = fresh.at(-1)!.sequence;
        pages[0] = atNewest
          ? { ...newest, messages: [...newest.messages, ...fresh], lastSequence: top, newestSequence: Math.max(newest.newestSequence, top) }
          : { ...newest, newestSequence: Math.max(newest.newestSequence, top) };
      }
      return { ...data, pages };
    });
  }, [key, queryClient]);

  const catchUp = useCallback(async () => {
    if (!conversationId || cursor.current === 0) return;
    if (catching.current) return catching.current;
    catching.current = (async () => {
      try {
        let more = true;
        while (more) {
          const changes = await api.changes(conversationId, cursor.current);
          merge(changes.messages);
          cursor.current = Math.max(cursor.current, changes.changeCursor);
          more = changes.hasMore;
        }
      } finally {
        catching.current = null;
      }
    })();
    return catching.current;
  }, [conversationId, merge]);

  // Coming back to the tab (or the network) repairs anything missed meanwhile.
  useEffect(() => {
    const onVisible = () => { if (document.visibilityState === "visible") void catchUp().catch(() => undefined); };
    document.addEventListener("visibilitychange", onVisible);
    window.addEventListener("online", onVisible);
    return () => {
      document.removeEventListener("visibilitychange", onVisible);
      window.removeEventListener("online", onVisible);
    };
  }, [catchUp]);

  const messages = useMemo(() => (query.data?.pages ?? []).slice().reverse().flatMap((page) => page.messages), [query.data]);
  const newestPage = query.data?.pages[0];
  const atNewest = newestPage ? (newestPage.messages.at(-1)?.sequence ?? 0) >= newestPage.newestSequence : true;

  return {
    messages,
    loading: query.isLoading,
    hasOlder: query.hasNextPage,
    hasNewer: query.hasPreviousPage,
    atNewest,
    loadOlder: () => void query.fetchNextPage(),
    loadNewer: () => void query.fetchPreviousPage(),
    merge,
    catchUp,
  };
}
