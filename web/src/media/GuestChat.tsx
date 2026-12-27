import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { backInBox } from "../api/backInBox";
import { ApiError } from "../api/client";
import { externalMeetingsApi } from "../api/externalMeetings";
import { guestChat, guestSend, type GuestChatMessage } from "../api/guest";
import { dateFormat } from "../format";

/** How often a guest's page asks for new messages, with the chat open and closed. */
const OPEN_MS = 3_000;
const CLOSED_MS = 10_000;

function merged(shown: GuestChatMessage[], arrived: GuestChatMessage[]): GuestChatMessage[] {
  const byId = new Map([...shown, ...arrived].map((message) => [message.id, message]));
  return [...byId.values()].sort((a, b) => a.sequence - b.sequence);
}

/**
 * The meeting's chat for someone without an account (T-1001): what is written while they are in the meeting, and a box for plain text.
 * Also for someone of another organisation, in the meeting through its organisation `hostId` (T-1015), or before and after the meeting
 * `meetingId` they accepted (T-1018).
 * It stays mounted while closed, so that `onNews` can mark the chat button. `onOff`: an organiser or the organisation took the chat away.
 */
export function GuestChat({ code, hostId, callId = "", meetingId, open, onClose, onNews, onOff }: { code?: string | null; hostId?: string | null; callId?: string; meetingId?: string; open: boolean; onClose: () => void;
  onNews: () => void; onOff: () => void }) {
  const { t, i18n } = useTranslation();
  const [messages, setMessages] = useState<GuestChatMessage[]>([]);
  const [text, setText] = useState("");
  const [error, setError] = useState<string | null>(null);
  const place = meetingId ? `meetings/${meetingId}` : `calls/${callId}`;
  const cursor = useRef(0);
  const list = useRef<HTMLOListElement>(null);
  const tell = useRef({ onNews, onOff, open });
  tell.current = { onNews, onOff, open };
  // A message sent again after a lost answer keeps its id, so it is stored once.
  const unsent = useRef<{ id: string; text: string } | null>(null);

  useEffect(() => {
    let live = true;
    let timer = 0;
    const ask = async () => {
      try {
        const page = await (hostId ? externalMeetingsApi.chat(hostId, place, cursor.current) : guestChat(code ?? "", callId, cursor.current));
        if (!live) return;
        cursor.current = page.cursor;
        if (page.messages.length > 0) {
          setMessages((shown) => merged(shown, page.messages));
          if (!tell.current.open && page.messages.some((message) => !message.mine && !message.deleted && !message.edited)) tell.current.onNews();
        }
      } catch (failure) {
        if (!live) return;
        // Taken away: the button and the panel go. Anything else is asked again.
        if (failure instanceof ApiError && failure.code === "meeting_chat_off") { tell.current.onOff(); return; }
      }
      timer = window.setTimeout(() => void ask(), open ? OPEN_MS : CLOSED_MS);
    };
    void ask();
    return () => { live = false; window.clearTimeout(timer); };
  }, [code, hostId, callId, place, open]);

  const newest = messages[messages.length - 1]?.id;
  useEffect(() => { if (open && list.current) list.current.scrollTop = list.current.scrollHeight; }, [newest, open]);

  const send = (event: React.FormEvent) => {
    event.preventDefault();
    const body = text.trim();
    if (!body) return;
    const message = unsent.current?.text === body ? unsent.current : { id: crypto.randomUUID(), text: body };
    unsent.current = message;
    setError(null);
    setText(""); // free at once: what is typed meanwhile stays (BUG-175)
    void (hostId ? externalMeetingsApi.say(hostId, place, message.id, body) : guestSend(code ?? "", callId, message.id, body)).then((stored) => {
      if (unsent.current === message) unsent.current = null;
      setMessages((shown) => merged(shown, [stored]));
    }).catch((failure: unknown) => {
      setText((typed) => backInBox(body, typed));
      setError(failure instanceof ApiError ? failure.message : t("call.lobbyChatFailed"));
    });
  };

  if (!open) return null;
  return (
    <aside className="bc-call-chat" aria-label={t("call.chat")}>
      <header><h2>{t("call.chat")}</h2><button type="button" onClick={onClose}>{t("call.dismiss")}</button></header>
      {messages.length === 0 && <p>{t(meetingId ? "calendar.externalChatEmpty" : "guest.chatEmpty")}</p>}
      <ol ref={list} aria-live="polite">{messages.map((message) => <li key={message.id}>
        <div className="bc-call-chat-who"><strong>{message.mine ? t("chat.you") : message.senderName}</strong>
          {message.guest && !message.mine && <> <small>{t("chat.noAccount")}</small></>}{" "}
          <time dateTime={message.sentAt}>{dateFormat(i18n.language, meetingId ? { dateStyle: "short", timeStyle: "short" } : { timeStyle: "short" }).format(new Date(message.sentAt))}</time></div>
        {message.deleted ? <span>{t("chat.deleted")}</span> : <>
          {message.text && <span>{message.text}</span>}
          {message.files.length > 0 && <small>{t(hostId ? "calendar.externalChatFiles" : "guest.chatFiles", { names: message.files.join(", ") })}</small>}
        </>}
      </li>)}</ol>
      <form onSubmit={send}>
        {error && <p role="alert">{error}</p>}
        <input value={text} maxLength={4000} aria-label={t("call.chatWrite")} placeholder={t("call.chatWrite")} onChange={(event) => setText(event.target.value)} />
        <button type="submit" disabled={!text.trim()}>{t("call.lobbyChatSend")}</button>
      </form>
    </aside>
  );
}
