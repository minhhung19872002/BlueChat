import { withMessageId } from "../../api/messageId";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { ActivityKind, ConversationType, type ActivityEntry, type Conversation, type FollowedPost } from "../../api/types";

type Sort = "mentions" | "recent";
/** A card's answer: for a followed thread, the activity items it marked read (to undo), or that the post itself was marked (T-981). */
interface Step { id: string; read: boolean; items?: string[]; marked?: boolean }

/** Followed channel threads with new replies (T-521), most recent first. */
export function followedDeck(posts: FollowedPost[]): FollowedPost[] {
  return posts.filter((post) => post.unread > 0).sort((a, b) => b.lastActivityAt.localeCompare(a.lastActivityAt));
}

const REPLY_KINDS: number[] = [ActivityKind.Reply, ActivityKind.ThreadReply];

/** Chats that need me: unread or marked unread, not left or hidden; a muted group or meeting chat only when it names me. */
export function catchUpDeck(conversations: Conversation[], sort: Sort): Conversation[] {
  const needs = conversations.filter((c) => !c.hasLeft && !c.hidden && (c.unreadCount > 0 || c.markedUnread)
    && (c.mentionedUnread || c.mutedUntil === null || (c.type !== ConversationType.Group && c.type !== ConversationType.Meeting)));
  const recent = (a: Conversation, b: Conversation) => (b.lastMessageAt ?? "").localeCompare(a.lastMessageAt ?? "");
  return [...needs].sort((a, b) => sort === "mentions" ? Number(!!b.mentionedUnread) - Number(!!a.mentionedUnread) || recent(a, b) : recent(a, b));
}

/**
 * Catch up (T-516; Microsoft Support "Catch up on all your conversations in one place", read 2026-12-14): every conversation that needs
 * me on "its own swipeable card"; swipe right or "Mark as read", swipe left or "Keep unread"; "Undo" brings the previous card back;
 * "Sort by" "@Mentions first" or "Recent"; reply without leaving; "Go to" the chat or mute it; at the end "You're all caught up".
 */
export function CatchUp({ conversations, titleOf, nameOf, onOpen, onOpenPost, onClose }: {
  conversations: Conversation[]; titleOf: (id: string) => string; nameOf: (userId: string) => string;
  onOpen: (id: string) => void; onOpenPost: (post: FollowedPost) => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [sort, setSort] = useState<Sort>("mentions");
  // Bumped to deal the cards again with what arrived since (T-522).
  const [round, setRound] = useState(0);
  const followed = useQuery({ queryKey: ["me", "followed-posts"], queryFn: api.followedPosts });
  const feed = useQuery({ queryKey: ["activity"], queryFn: api.activity });
  // The cards are those needing me when Catch up opened (or the sort changed): answering one does not reshuffle the rest. Followed
  // threads with new replies (T-521) come after the chats, most recent first.
  const deck = useMemo(() => {
    const chats = catchUpDeck(conversations, sort).map((c) => ({ id: c.id, at: c.lastMessageAt ?? "" }));
    const threads = followedDeck(followed.data ?? []).map((p) => ({ id: p.postId, at: p.lastActivityAt }));
    return (sort === "recent" ? [...chats, ...threads].sort((a, b) => b.at.localeCompare(a.at)) : [...chats, ...threads]).map((card) => card.id);
  }, [sort, followed.isSuccess, round]);
  const [done, setDone] = useState<Step[]>([]);
  const [reply, setReply] = useState("");
  // A reply on its way holds its card: the next one comes when it is in, and a reply that could not be sent stays in its box (BUG-175).
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const start = useRef<number | null>(null);
  const answered = new Set(done.map((step) => step.id));
  // Chats and threads that came to need me after the cards were dealt (T-522).
  const dealt = new Set(deck);
  const arrived = catchUpDeck(conversations, "recent").filter((c) => !dealt.has(c.id)).length
    + followedDeck(followed.data ?? []).filter((p) => !dealt.has(p.postId)).length;
  const currentId = deck.find((id) => !answered.has(id)) ?? null;
  const current = conversations.find((c) => c.id === currentId) ?? null;
  const post = current ? null : (followed.data ?? []).find((p) => p.postId === currentId) ?? null;
  const replies = post ? (feed.data ?? []).filter((item) => item.conversationId === post.postId && !item.read && REPLY_KINDS.includes(item.kind)) : [];
  const page = useQuery({
    queryKey: ["catch-up", currentId], enabled: current !== null,
    queryFn: () => api.messages(current!.id, { after: current!.lastReadSequence, limit: 20 }),
  });
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["chats"] });
  const fail = (failure: unknown) => setError(failure instanceof Error ? failure.message : t("chat.catchUp.failed"));

  const refreshThreads = () => {
    void queryClient.invalidateQueries({ queryKey: ["me", "followed-posts"] });
    void queryClient.invalidateQueries({ queryKey: ["activity"] });
  };
  const answer = (read: boolean) => {
    if (post?.byChannel) {
      setError(null);
      setDone((steps) => [...steps, { id: post.postId, read, marked: read, items: [] }]);
      if (read) void api.markFollowedPost(post.postId, true).then(refreshThreads).catch(fail);
      return;
    }
    if (post) {
      setError(null);
      const items = read ? replies.map((item: ActivityEntry) => item.id) : [];
      setDone((steps) => [...steps, { id: post.postId, read, items }]);
      if (items.length > 0) void Promise.all(items.map((item) => api.activityRead(item, true))).then(refreshThreads).catch(fail);
      return;
    }
    if (!current) return;
    setError(null);
    setReply("");
    const id = current.id;
    const newest = page.data?.newestSequence ?? current.lastReadSequence;
    setDone((steps) => [...steps, { id, read }]);
    if (read) void api.markConversationRead(id, newest).then(refresh).catch(fail);
  };
  const undo = () => {
    const last = done[done.length - 1];
    if (!last) return;
    setDone((steps) => steps.slice(0, -1));
    if (last.marked) void api.markFollowedPost(last.id, false).then(refreshThreads).catch(fail);
    else if (last.items) {
      if (last.items.length > 0) void Promise.all(last.items.map((item) => api.activityRead(item, false))).then(refreshThreads).catch(fail);
    } else if (last.read) void api.listAction(last.id, "markUnread").then(refresh).catch(fail);
  };
  const send = () => {
    if (!current || sending || !reply.trim()) return;
    const text = reply.trim();
    setError(null);
    setSending(true);
    void withMessageId(["catch-up", current.id, text], (id) => api.sendMessage(current.id, id, text)).then(() => answer(true)).catch(fail)
      .finally(() => setSending(false));
  };

  const messages = (page.data?.messages ?? []).filter((m) => !m.isDeleted && m.event === null && m.sequence > (current?.lastReadSequence ?? 0));
  return <section className="bc-catchup" role="dialog" aria-label={t("chat.catchUp.title")}>
    <header>
      <h2>{t("chat.catchUp.title")}</h2>
      <button type="button" onClick={undo} disabled={done.length === 0}>{t("chat.catchUp.undo")}</button>
      <label>{t("chat.catchUp.sortBy")}
        <select value={sort} onChange={(e) => { setSort(e.target.value as Sort); setDone([]); }}>
          <option value="mentions">{t("chat.catchUp.mentionsFirst")}</option>
          <option value="recent">{t("chat.catchUp.recent")}</option>
        </select>
      </label>
      <button type="button" onClick={onClose}>{t("chat.catchUp.close")}</button>
    </header>
    {error && <p role="alert">{error}</p>}
    {post && <>
      <p>{t("chat.catchUp.left", { count: deck.length - answered.size })}</p>
      <article className="bc-catchup-card" aria-label={post.subject || post.text} tabIndex={0}
        onPointerDown={(e) => { start.current = e.clientX; }}
        onPointerUp={(e) => {
          const moved = start.current === null ? 0 : e.clientX - start.current;
          start.current = null;
          if (!sending && Math.abs(moved) > 80) answer(moved > 0);
        }}
        onKeyDown={(e) => { if (sending || e.target !== e.currentTarget) return; if (e.key === "ArrowRight") answer(true); else if (e.key === "ArrowLeft") answer(false); }}>
        <h3>{post.subject || post.text}</h3>
        <p>{t("chat.catchUp.followedIn", { channel: post.channelName, team: post.teamName })}</p>
        <div><button type="button" onClick={() => onOpenPost(post)}>{t("chat.catchUp.goToPost")}</button></div>
        {replies.length === 0 && <p>{t("quickViews.newReplies", { count: post.unread })}</p>}
        <ol>{replies.map((item) => <li key={item.id}><strong>{item.actorName ?? ""}</strong> {item.preview ?? ""}</li>)}</ol>
      </article>
      <footer>
        <button type="button" disabled={sending} onClick={() => answer(false)}>{t("chat.catchUp.keepUnread")}</button>
        <button type="button" className="bc-primary" disabled={sending} onClick={() => answer(true)}>{t("chat.catchUp.markRead")}</button>
      </footer>
    </>}
    {post ? null : current === null ? <>
      <p role="status">{t("chat.catchUp.allCaughtUp")}</p>
      {/* "If new items arrive later, a dot badge lets you know there's more to review" (T-522). */}
      {arrived > 0 && <button type="button" className="bc-catchup-more" onClick={() => { setDone([]); setRound((n) => n + 1); }}>
        <span className="bc-catchup-dot" aria-hidden="true" />{t("chat.catchUp.more", { count: arrived })}</button>}
    </> : <>
      <p>{t("chat.catchUp.left", { count: deck.length - answered.size })}</p>
      <article className="bc-catchup-card" aria-label={titleOf(current.id)} tabIndex={0}
        onPointerDown={(e) => { start.current = e.clientX; }}
        onPointerUp={(e) => {
          const moved = start.current === null ? 0 : e.clientX - start.current;
          start.current = null;
          if (!sending && Math.abs(moved) > 80) answer(moved > 0);
        }}
        onKeyDown={(e) => { if (sending || e.target !== e.currentTarget) return; if (e.key === "ArrowRight") answer(true); else if (e.key === "ArrowLeft") answer(false); }}>
        <h3>{titleOf(current.id)}{current.mentionedUnread && <span className="bc-chat-mention-mark" aria-label={t("chat.mentionedMark")}>@</span>}</h3>
        <div>
          <button type="button" onClick={() => onOpen(current.id)}>{t("chat.catchUp.goTo")}</button>
          {current.mutedUntil === null && <button type="button" disabled={sending} onClick={() => void api.listAction(current.id, "mute")
            .then(() => { refresh(); answer(false); }).catch(fail)}>{t("chat.catchUp.mute")}</button>}
        </div>
        {page.isLoading ? <p>{t("chat.catchUp.loading")}</p> : <ol>
          {messages.map((m) => <li key={m.id}><strong>{nameOf(m.senderId)}</strong> {m.bodyText}</li>)}
        </ol>}
        <form onSubmit={(e) => { e.preventDefault(); send(); }}>
          <input aria-label={t("chat.catchUp.reply")} placeholder={t("chat.catchUp.reply")} value={reply} maxLength={28000} readOnly={sending} onChange={(e) => setReply(e.target.value)} />
          <button type="submit" disabled={sending || !reply.trim()}>{t("chat.catchUp.send")}</button>
        </form>
      </article>
      <footer>
        <button type="button" disabled={sending} onClick={() => answer(false)}>{t("chat.catchUp.keepUnread")}</button>
        <button type="button" className="bc-primary" disabled={sending} onClick={() => answer(true)}>{t("chat.catchUp.markRead")}</button>
      </footer>
    </>}
  </section>;
}
