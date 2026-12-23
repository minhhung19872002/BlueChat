import { useInfiniteQuery, useQueryClient, type InfiniteData } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useRef } from "react";
import { api } from "../../api/client";
import type { ChatMessage, MessagePage } from "../../api/types";

/** Messages before `before` (newest first page) or after `after` (newer pages after a jump). */
export interface PageParam { before?: number; after?: number }

const PAGE = 50;
/** Pages kept in the window; going further in one direction drops pages at the other end, which paging fetches again. A
 * long scroll back through history then keeps memory and the DOM at most MAX_PAGES × PAGE messages. */
export const MAX_PAGES = 10;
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
  // Change numbers are counted per conversation, so the cursor and the running catch-up belong to one conversation;
  // null until the first page tells where the conversation's change feed stands (0 is a real position).
  const cursor = useRef<{ conversationId: string | null; value: number | null }>({ conversationId, value: null });
  const catching = useRef<{ conversationId: string; run: Promise<void>; again: boolean } | null>(null);

  const query = useInfiniteQuery({
    queryKey: key,
    enabled: conversationId !== null,
    initialPageParam: (anchor ? { before: anchor + Math.floor(PAGE / 2) + 1 } : { before: LATEST }) as PageParam,
    queryFn: ({ pageParam }) => api.messages(conversationId!, { ...pageParam, limit: PAGE }),
    // Older pages continue from the oldest message held. A page fetched going forward ("after") says nothing about older
    // ones, and after maxPages dropped the old end it may be the oldest page left, so it only stops at the first message.
    getNextPageParam: (oldest: MessagePage, _pages, param: PageParam) => {
      const first = oldest.messages[0]?.sequence;
      if (first === undefined) return undefined;
      if (param.before !== undefined) return oldest.hasMore ? { before: first } : undefined;
      return first > 1 ? { before: first } : undefined;
    },
    getPreviousPageParam: (newest: MessagePage, _pages, param: PageParam) => {
      const last = newest.messages.at(-1)?.sequence ?? param.after ?? 0;
      return last < newest.newestSequence ? { after: last } : undefined;
    },
    staleTime: Infinity,
    maxPages: MAX_PAGES,
  });

  useEffect(() => { cursor.current = { conversationId, value: null }; }, [conversationId, anchor]);
  const firstCursor = query.data?.pages[0]?.changeCursor;
  useEffect(() => {
    if (firstCursor !== undefined && cursor.current.conversationId === conversationId && cursor.current.value === null) {
      cursor.current = { conversationId, value: firstCursor };
    }
  }, [conversationId, firstCursor]);

  /**
   * Replaces known messages with newer versions and inserts unknown ones where their sequence belongs: inside a loaded
   * page, or after the newest one when the window reaches the newest message. Messages can arrive out of order (a sent
   * message answered before an earlier one from someone else), so position comes from the sequence, not arrival.
   */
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
      const fresh = [...byId.values()].filter((message) => !known.has(message.id)).sort((a, b) => a.sequence - b.sequence);
      for (const message of fresh) {
        const newest = pages[0]!;
        const lastShown = newest.messages.at(-1)?.sequence ?? 0;
        if (message.sequence > lastShown) {
          // Beyond the window: shown only when the window reaches the newest message; otherwise "newer" paging fetches it.
          const atNewest = lastShown >= newest.newestSequence;
          pages[0] = atNewest
            ? { ...newest, messages: [...newest.messages, message], lastSequence: message.sequence, newestSequence: Math.max(newest.newestSequence, message.sequence) }
            : { ...newest, newestSequence: Math.max(newest.newestSequence, message.sequence) };
          continue;
        }
        const index = pages.findIndex((page) => page.messages.length > 0 && page.messages[0]!.sequence <= message.sequence);
        if (index < 0) continue; // older than everything loaded: "older" paging will fetch it
        const page = pages[index]!;
        const at = page.messages.findIndex((item) => item.sequence > message.sequence);
        const messages = [...page.messages];
        messages.splice(at < 0 ? messages.length : at, 0, message);
        pages[index] = { ...page, messages };
      }
      return { ...data, pages };
    });
  }, [key, queryClient]);

  /** Fetches every change after the cursor. A request made while one runs is not lost: the running one goes round again. */
  const catchUp = useCallback(async () => {
    if (!conversationId) return;
    const running = catching.current;
    if (running && running.conversationId === conversationId) {
      running.again = true;
      return running.run;
    }

    const state = { conversationId, again: true, run: Promise.resolve() };
    state.run = (async () => {
      try {
        while (state.again) {
          state.again = false;
          const position = cursor.current;
          if (position.conversationId !== conversationId || position.value === null) return;
          let more = true;
          let after = position.value;
          while (more) {
            const changes = await api.changes(conversationId, after);
            merge(changes.messages);
            after = Math.max(after, changes.changeCursor);
            more = changes.hasMore;
          }
          // The user may have switched chats meanwhile; only this chat's cursor moves.
          if (cursor.current.conversationId === conversationId) {
            cursor.current = { conversationId, value: Math.max(cursor.current.value ?? 0, after) };
          }
        }
      } finally {
        if (catching.current === state) catching.current = null;
      }
    })();
    catching.current = state;
    return state.run;
  }, [conversationId, merge]);

  // Coming back to a chat whose window is still cached (realtime events only reach the open chat) fetches what changed
  // while another chat was open (BUG-099). The cursor effect above has already taken the cached page's position.
  useEffect(() => {
    if (conversationId && queryClient.getQueryData(key)) void catchUp().catch(() => undefined);
  }, [key, catchUp, conversationId, queryClient]);

  // Coming back to the tab (or the network), or the realtime connection coming up (BUG-179), repairs anything missed meanwhile.
  useEffect(() => {
    const onVisible = () => { if (document.visibilityState === "visible") void catchUp().catch(() => undefined); };
    document.addEventListener("visibilitychange", onVisible);
    window.addEventListener("online", onVisible);
    const onConnected = () => void catchUp().catch(() => undefined);
    window.addEventListener("bc:connected", onConnected);
    return () => {
      document.removeEventListener("visibilitychange", onVisible);
      window.removeEventListener("online", onVisible);
      window.removeEventListener("bc:connected", onConnected);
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
