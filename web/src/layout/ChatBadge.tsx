import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { unreadChatCount } from "../api/activityBadge";
import { onEvent } from "../realtime/gateway";

/** How many chats have something unread (T-092), on the Chat app of the rail; it follows new messages and reading. */
export function ChatBadge() {
  const { t } = useTranslation();
  const [count, setCount] = useState(0);
  useEffect(() => {
    let live = true;
    let timer: number | null = null;
    const load = () => {
      if (timer !== null) return;
      // Several events in a burst (a busy chat, reading on another device) ask once.
      timer = window.setTimeout(() => {
        timer = null;
        void unreadChatCount().then((value) => { if (live) setCount(value); }).catch(() => undefined);
      }, 400);
    };
    load();
    const off = onEvent((event) => {
      // New messages, and my own list changing (read, marked unread, muted, hidden) on any of my devices.
      if ((event.type === "chat.message.created" && !(event.payload as { inChannel?: boolean } | null)?.inChannel) || event.type === "chat.list.changed") load();
    });
    window.addEventListener("bc:connected", load); // what came while not connected (BUG-180)
    return () => { live = false; off(); window.removeEventListener("bc:connected", load); if (timer !== null) window.clearTimeout(timer); };
  }, []);
  return count > 0 ? <span className="bc-rail-badge" aria-label={t("chat.badge", { count })}>{count > 99 ? "99+" : count}</span> : null;
}
