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

  useEffect(() => {
    let live = true;
    const merge = (incoming: ChatMessage[]) => setMessages((current) => {
      const byId = new Map(current.map((m) => [m.id, m]));
      for (const m of incoming) byId.set(m.id, m);
      const all = [...byId.values()].sort((a, b) => a.sequence - b.sequence).slice(-PAGE * 2);
      newest.current = Math.max(newest.current, ...all.map((m) => m.sequence));
      return all;
    });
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
  }, [conversationId]);

  // The newest message stays in view.
  useEffect(() => { if (list.current) list.current.scrollTop = list.current.scrollHeight; }, [messages]);

  const shown = useMemo(() => messages.filter((m) => m.event === null && !m.isDeleted && (m.poll || m.bodyText.trim())), [messages]);

  const send = () => {
    const body = text.trim();
    if (!body) return;
    setText("");
    setFailed(false);
    void api.sendMessage(conversationId, crypto.randomUUID(), body).catch(() => { setText(body); setFailed(true); });
  };

  return (
    <aside className="bc-call-chat" aria-label={t("call.chat")}>
      <header>
        <h2>{t("call.chat")}</h2>
        {canPoll && pollsAllowed && <button type="button" onClick={() => setPolling(true)}>{t("poll.new")}</button>}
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
          <button type="submit" disabled={!text.trim()}>{t("call.replySend")}</button>
        </form>}
      <PollDialog open={polling} onClose={() => setPolling(false)} onCreate={async (poll) => { await pollsApi.createInChat(conversationId, poll); }} />
    </aside>
  );
}
