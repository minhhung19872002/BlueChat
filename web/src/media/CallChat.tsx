import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { meetingsApi } from "../api/meetings";
import { pollsApi } from "../api/polls";
import type { ChatMessage } from "../api/types";
import { PollCard } from "../modules/chat/PollCard";
import { useAppAllowed } from "../modules/apps/appAccess";
import { PollDialog } from "../modules/chat/PollDialog";
import { PollDrafts } from "../modules/chat/PollDrafts";
import { onEvent } from "../realtime/gateway";

const PAGE = 30;

/**
 * The call's chat beside the call (T-136 "chat trong cuộc gọi"): the newest messages of the chat the call belongs to, new
 * ones as they arrive, and a box to write. The full chat (replies, files, reactions) stays on the Chat screen. Polls show
 * and are answered here, and those who may run them (T-171) start one; they stay in the chat after the meeting.
 * A channel meeting's chat is its post's thread: it is read and written through the channel (BUG-120).
 */
export function CallChat({ conversationId, meetingId = null, canPoll = false, runsMeeting = false, onClose }: {
  conversationId: string; meetingId?: string | null; canPoll?: boolean; onClose: () => void;
  /** Organiser or co-organiser: launches the polls prepared for the meeting (T-171). */
  runsMeeting?: boolean;
}) {
  // The meeting's "chat" option (T-156): Off locks the box; during the call "only while the meeting is on" stays open.
  const [chatOff, setChatOff] = useState(false);
  useEffect(() => {
    if (!meetingId) return;
    let live = true;
    const load = () => void meetingsApi.options(meetingId).then((o) => { if (live) setChatOff(o.chat === "Off"); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      // The event carries the call (BUG-114).
      if (event.type === "call.changed" && (event.payload as { call?: { conversationId?: unknown } } | null)?.call?.conversationId === conversationId) load();
    });
    return () => { live = false; off(); };
  }, [meetingId, conversationId]);
  const [polling, setPolling] = useState(false);
  const pollsAllowed = useAppAllowed("polls");
  const { t } = useTranslation();
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [names, setNames] = useState<Map<string, string>>(new Map());
  const [text, setText] = useState("");
  const [failed, setFailed] = useState(false);
  const newest = useRef(0);
  const list = useRef<HTMLOListElement>(null);
  // undefined while the meeting is read; null for a chat of its own.
  const [thread, setThread] = useState<{ teamId: string; channelId: string } | null | undefined>(meetingId ? undefined : null);
  useEffect(() => {
    if (!meetingId) { setThread(null); return; }
    let live = true;
    void meetingsApi.get(meetingId)
      .then((m) => { if (live) setThread(m.teamId && m.channelId ? { teamId: m.teamId, channelId: m.channelId } : null); })
      .catch(() => { if (live) setThread(null); });
    return () => { live = false; };
  }, [meetingId]);
  const teamId = thread?.teamId ?? null;
  const channelId = thread?.channelId ?? null;

  useEffect(() => {
    if (thread === undefined) return;
    let live = true;
    const merge = (incoming: ChatMessage[]) => setMessages((current) => {
      const byId = new Map(current.map((m) => [m.id, m]));
      for (const m of incoming) byId.set(m.id, m);
      const all = [...byId.values()].sort((a, b) => a.sequence - b.sequence).slice(-PAGE * 2);
      newest.current = Math.max(newest.current, ...all.map((m) => m.sequence));
      return all;
    });
    if (teamId && channelId) {
      const load = () => void api.channelPost(teamId, channelId, conversationId)
        .then((post) => { if (live) merge([post.post, ...post.replies]); }).catch(() => undefined);
      load();
      void api.teamMembers(teamId)
        .then((members) => { if (live) setNames(new Map(members.map((m) => [m.userId, m.displayName]))); }).catch(() => undefined);
      const off = onEvent((event) => {
        if (event.type === "channel.activity" && (event.payload as { postId?: unknown } | null)?.postId === conversationId) load();
      });
      return () => { live = false; off(); };
    }
    void api.messages(conversationId, { before: Number.MAX_SAFE_INTEGER, limit: PAGE })
      .then((page) => { if (live) merge(page.messages); }).catch(() => undefined);
    void api.members(conversationId)
      .then((members) => { if (live) setNames(new Map(members.map((m) => [m.userId, m.displayName]))); }).catch(() => undefined);
    const off = onEvent((event) => {
      const payload = event.payload as { conversationId?: unknown } | null;
      if (event.type === "chat.message.created" && payload?.conversationId === conversationId) {
        void api.messages(conversationId, { after: newest.current, limit: PAGE })
          .then((page) => { if (live) merge(page.messages); }).catch(() => undefined);
      }
    });
    return () => { live = false; off(); };
  }, [conversationId, thread, teamId, channelId]);

  // The newest message stays in view.
  useEffect(() => { if (list.current) list.current.scrollTop = list.current.scrollHeight; }, [messages]);

  const shown = useMemo(() => messages.filter((m) => m.event === null && !m.isDeleted && (m.poll || m.bodyText.trim())), [messages]);

  const send = () => {
    const body = text.trim();
    // Until the meeting is read it is not known whether this chat is a channel thread.
    if (!body || thread === undefined) return;
    setText("");
    setFailed(false);
    const sent = teamId && channelId ? api.replyToPost(teamId, channelId, conversationId, crypto.randomUUID(), body)
      : api.sendMessage(conversationId, crypto.randomUUID(), body);
    void sent.catch(() => { setText(body); setFailed(true); });
  };

  return (
    <aside className="bc-call-chat" aria-label={t("call.chat")}>
      <header>
        <h2>{t("call.chat")}</h2>
        {canPoll && pollsAllowed && thread === null && <button type="button" onClick={() => setPolling(true)}>{t("poll.new")}</button>}
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      {canPoll && pollsAllowed && meetingId && runsMeeting && <PollDrafts meetingId={meetingId} mode="launch" />}
      <ol ref={list}>
        {shown.map((m) => (
          <li key={m.id}>
            <strong>{names.get(m.senderId) ?? ""}</strong>
            {m.poll ? <PollCard poll={m.poll} /> : <span>{m.bodyText}</span>}
          </li>
        ))}
      </ol>
      {failed && <p role="alert">{t("call.replyFailed")}</p>}
      {chatOff ? <p className="bc-call-chat-off" role="status">{t("call.chatOff")}</p>
        : <form onSubmit={(event) => { event.preventDefault(); send(); }}>
          <input aria-label={t("call.chatWrite")} placeholder={t("call.chatWrite")} value={text} maxLength={4000}
            onChange={(event) => setText(event.target.value)} />
          <button type="submit" disabled={!text.trim() || thread === undefined}>{t("call.replySend")}</button>
        </form>}
      <PollDialog open={polling} onClose={() => setPolling(false)} onCreate={async (poll) => { await pollsApi.createInChat(conversationId, poll); }} />
    </aside>
  );
}
