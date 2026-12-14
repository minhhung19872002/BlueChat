import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { ConversationType, type Conversation } from "../../api/types";

type Sort = "mentions" | "recent";
interface Step { id: string; read: boolean }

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
export function CatchUp({ conversations, titleOf, nameOf, onOpen, onClose }: {
  conversations: Conversation[]; titleOf: (id: string) => string; nameOf: (userId: string) => string;
  onOpen: (id: string) => void; onClose: () => void;
}) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [sort, setSort] = useState<Sort>("mentions");
  // The cards are those needing me when Catch up opened (or the sort changed): answering one does not reshuffle the rest.
  const deck = useMemo(() => catchUpDeck(conversations, sort).map((c) => c.id), [sort]);
  const [done, setDone] = useState<Step[]>([]);
  const [reply, setReply] = useState("");
  const [error, setError] = useState<string | null>(null);
  const start = useRef<number | null>(null);
  const answered = new Set(done.map((step) => step.id));
  const currentId = deck.find((id) => !answered.has(id)) ?? null;
  const current = conversations.find((c) => c.id === currentId) ?? null;
  const page = useQuery({
    queryKey: ["catch-up", currentId], enabled: current !== null,
    queryFn: () => api.messages(current!.id, { after: current!.lastReadSequence, limit: 20 }),
  });
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["chats"] });
  const fail = (failure: unknown) => setError(failure instanceof Error ? failure.message : t("chat.catchUp.failed"));

  const answer = (read: boolean) => {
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
    if (last.read) void api.listAction(last.id, "markUnread").then(refresh).catch(fail);
  };
  const send = () => {
    if (!current || !reply.trim()) return;
    const text = reply.trim();
    setReply("");
    void api.sendMessage(current.id, crypto.randomUUID(), text).then(() => answer(true)).catch(fail);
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
    {current === null ? <p role="status">{t("chat.catchUp.allCaughtUp")}</p> : <>
      <p>{t("chat.catchUp.left", { count: deck.length - answered.size })}</p>
      <article className="bc-catchup-card" aria-label={titleOf(current.id)} tabIndex={0}
        onPointerDown={(e) => { start.current = e.clientX; }}
        onPointerUp={(e) => {
          const moved = start.current === null ? 0 : e.clientX - start.current;
          start.current = null;
          if (Math.abs(moved) > 80) answer(moved > 0);
        }}
        onKeyDown={(e) => { if (e.key === "ArrowRight") answer(true); else if (e.key === "ArrowLeft") answer(false); }}>
        <h3>{titleOf(current.id)}{current.mentionedUnread && <span className="bc-chat-mention-mark" aria-label={t("chat.mentionedMark")}>@</span>}</h3>
        <div>
          <button type="button" onClick={() => onOpen(current.id)}>{t("chat.catchUp.goTo")}</button>
          {current.mutedUntil === null && <button type="button" onClick={() => void api.listAction(current.id, "mute")
            .then(() => { refresh(); answer(false); }).catch(fail)}>{t("chat.catchUp.mute")}</button>}
        </div>
        {page.isLoading ? <p>{t("chat.catchUp.loading")}</p> : <ol>
          {messages.map((m) => <li key={m.id}><strong>{nameOf(m.senderId)}</strong> {m.bodyText}</li>)}
        </ol>}
        <form onSubmit={(e) => { e.preventDefault(); send(); }}>
          <input aria-label={t("chat.catchUp.reply")} placeholder={t("chat.catchUp.reply")} value={reply} maxLength={28000} onChange={(e) => setReply(e.target.value)} />
          <button type="submit" disabled={!reply.trim()}>{t("chat.catchUp.send")}</button>
        </form>
      </article>
      <footer>
        <button type="button" onClick={() => answer(false)}>{t("chat.catchUp.keepUnread")}</button>
        <button type="button" className="bc-primary" onClick={() => answer(true)}>{t("chat.catchUp.markRead")}</button>
      </footer>
    </>}
  </section>;
}
