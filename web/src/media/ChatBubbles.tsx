import { AudioMutedOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { onEvent } from "../realtime/gateway";

/** How long a bubble stays, and how many show at once (the newest last). */
export const BUBBLE_MS = 6000;
const MAX_BUBBLES = 3;

interface Bubble { id: string; sender: string; text: string }

/**
 * New messages of the meeting's chat floating over the call while the chat is closed (Microsoft Support "Chat in Microsoft Teams
 * meetings", read 2026-12-14: "chat bubbles that appear in the main meeting window"; "Don't show chat bubbles" in the meeting's
 * settings; "select Mute in the chat bubble" hides them for a while). Selecting a bubble opens the chat; Mute hides them until the
 * chat is opened. My own messages do not float.
 */
export function ChatBubbles({ conversationId, me, onOpen }: { conversationId: string; me?: string; onOpen: () => void }) {
  const { t } = useTranslation();
  const [bubbles, setBubbles] = useState<Bubble[]>([]);
  const [muted, setMuted] = useState(false);
  const timers = useRef(new Set<number>());
  useEffect(() => {
    const off = onEvent((event) => {
      if (event.type !== "chat.message.created") return;
      const payload = event.payload as { conversationId?: unknown; message?: { id?: unknown; senderId?: unknown; preview?: unknown; files?: unknown; senderName?: unknown } } | null;
      const message = payload?.message;
      if (payload?.conversationId !== conversationId || !message || typeof message.preview !== "string") return;
      // Only files: their names (BUG-164).
      const text = message.preview.trim() ? message.preview : typeof message.files === "string" ? message.files : "";
      if (!text) return;
      if (me && message.senderId === me) return;
      const bubble = { id: String(message.id), sender: typeof message.senderName === "string" ? message.senderName : "", text };
      setBubbles((current) => [...current.filter((b) => b.id !== bubble.id), bubble].slice(-MAX_BUBBLES));
      const timer = window.setTimeout(() => {
        timers.current.delete(timer);
        setBubbles((current) => current.filter((b) => b.id !== bubble.id));
      }, BUBBLE_MS);
      timers.current.add(timer);
    });
    const pending = timers.current;
    return () => { off(); pending.forEach((timer) => window.clearTimeout(timer)); pending.clear(); };
  }, [conversationId, me]);
  if (muted || bubbles.length === 0) return null;
  return <ol className="bc-call-bubbles" aria-label={t("call.bubbles")} aria-live="polite">
    {bubbles.map((bubble) => <li key={bubble.id}>
      <button type="button" className="bc-call-bubble" onClick={onOpen} aria-label={t("call.bubbleOpen", { name: bubble.sender, text: bubble.text })}>
        <strong>{bubble.sender}</strong><span>{bubble.text}</span>
      </button>
      <button type="button" className="bc-call-bubble-mute" aria-label={t("call.bubblesMute")} title={t("call.bubblesMute")}
        onClick={() => { setMuted(true); setBubbles([]); }}><AudioMutedOutlined aria-hidden="true" /></button>
    </li>)}
  </ol>;
}
