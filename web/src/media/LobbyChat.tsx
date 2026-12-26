import { dateFormat } from "../format";
import { backInBox } from "../api/backInBox";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, type LobbyMessage } from "../api/calls";
import { onEvent } from "../realtime/gateway";

/**
 * The lobby chat (T-711; Microsoft Support "Using the lobby in Microsoft Teams meetings", read 2026-12-16): the organisers write to the
 * people waiting "to communicate delays, waiting times, or any prerequisites"; those waiting only read, and "will only see messages sent
 * while they were in the lobby". Plain text: no reactions, replies, mentions or files. `onArrive` tells the waiting screen a message came,
 * so it opens the pane ("the lobby chat pane will open automatically for attendees").
 */
export function LobbyChat({ callId, canSend, onArrive }: { callId: string; canSend: boolean; onArrive?: () => void }) {
  const { t } = useTranslation();
  const [messages, setMessages] = useState<LobbyMessage[]>([]);
  const [text, setText] = useState("");
  const [failed, setFailed] = useState(false);
  const arrive = useRef(onArrive);
  arrive.current = onArrive;
  useEffect(() => {
    let live = true;
    const load = () => void callsApi.lobbyMessages(callId).then((list) => {
      if (live) setMessages((shown) => [...list, ...shown.filter((item) => !list.some((loaded) => loaded.id === item.id))]);
    }).catch(() => undefined);
    load();
    window.addEventListener("bc:connected", load);
    const stop = onEvent((event) => {
      const payload = event.payload as { callId?: string; message?: LobbyMessage } | null;
      if (event.type !== "call.lobbyMessage" || payload?.callId !== callId || !payload.message) return;
      const message = payload.message;
      setMessages((shown) => shown.some((item) => item.id === message.id) ? shown : [...shown, message]);
      arrive.current?.();
    });
    return () => { live = false; stop(); window.removeEventListener("bc:connected", load); };
  }, [callId]);
  const send = (event: React.FormEvent) => {
    event.preventDefault();
    const body = text.trim();
    if (!body) return;
    setFailed(false);
    setText(""); // free at once: what is typed meanwhile stays (BUG-175)
    void callsApi.sendLobbyMessage(callId, body).then((message) => {
      setMessages((shown) => shown.some((item) => item.id === message.id) ? shown : [...shown, message]);
    }).catch(() => { setText((typed) => backInBox(body, typed)); setFailed(true); });
  };
  return (
    <section className="bc-lobby-chat" aria-label={t("call.lobbyChat")}>
      <h3>{t("call.lobbyChat")}</h3>
      {messages.length === 0 ? <p className="bc-lobby-chat-empty">{t(canSend ? "call.lobbyChatHint" : "call.lobbyChatNone")}</p>
        : <ol aria-live="polite">{messages.map((message) => <li key={message.id}>
          <strong>{message.senderName}</strong>{" "}
          <time dateTime={message.sentAt}>{dateFormat(undefined, { hour: "2-digit", minute: "2-digit" }).format(new Date(message.sentAt))}</time>
          <p>{message.text}</p>
        </li>)}</ol>}
      {canSend && <form onSubmit={send}>
        <input value={text} maxLength={1000} aria-label={t("call.lobbyChatInput")} placeholder={t("call.lobbyChatInput")}
          onChange={(event) => setText(event.target.value)} />
        <button type="submit" disabled={!text.trim()}>{t("call.lobbyChatSend")}</button>
      </form>}
      {failed && <p role="alert">{t("call.lobbyChatFailed")}</p>}
    </section>
  );
}

/** While the lobby chat pane is closed on the waiting screen: opens it when the organisers write (T-711). */
export function LobbyArrivals({ callId, onArrive }: { callId: string; onArrive: () => void }) {
  const arrive = useRef(onArrive);
  arrive.current = onArrive;
  useEffect(() => onEvent((event) => {
    const payload = event.payload as { callId?: string } | null;
    if (event.type === "call.lobbyMessage" && payload?.callId === callId) arrive.current();
  }), [callId]);
  return null;
}
