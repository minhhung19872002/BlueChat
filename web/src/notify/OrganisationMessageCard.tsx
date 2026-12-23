import { CloseOutlined, NotificationOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { organisationMessages, reportOrganisationMessage, type OrganisationMessage } from "../api/organisationMessages";
import { useActiveCall } from "../media/activeCall";
import "./OrganisationMessageCard.css";

/** Someone who keeps BlueChat open all day still gets the day's messages. */
const ASK_EVERY_MS = 30 * 60_000;

/** The organisation's messages (P-CHAT-18), one at a time, urgent ones first; not over a call. Closing one closes it in every product. */
export function OrganisationMessageCard() {
  const { t } = useTranslation();
  const [messages, setMessages] = useState<OrganisationMessage[]>([]);
  const inCall = useActiveCall((state) => state.conversationId !== null);
  const told = useRef(new Set<string>());
  const closed = useRef(new Set<string>());
  useEffect(() => {
    let live = true;
    const ask = () => void organisationMessages().then((items) => { if (live) setMessages(items.filter((item) => !closed.current.has(item.id))); }, () => undefined);
    ask();
    const timer = window.setInterval(ask, ASK_EVERY_MS);
    return () => { live = false; window.clearInterval(timer); };
  }, []);
  const [visible, setVisible] = useState(() => document.visibilityState !== "hidden");
  useEffect(() => {
    const look = () => setVisible(document.visibilityState !== "hidden");
    document.addEventListener("visibilitychange", look);
    return () => document.removeEventListener("visibilitychange", look);
  }, []);
  const message = inCall ? undefined : messages.find((item) => !item.endAt || new Date(item.endAt) > new Date());
  // Seen means on a screen someone may look at, not in a hidden tab.
  const seen = visible ? message?.id : undefined;
  useEffect(() => {
    if (!seen || told.current.has(seen)) return;
    told.current.add(seen);
    void reportOrganisationMessage(seen, "SHOWN");
  }, [seen]);
  if (!message) return null;
  const close = () => {
    closed.current.add(message.id);
    setMessages((items) => items.filter((item) => item.id !== message.id));
    void reportOrganisationMessage(message.id, "DISMISSED");
  };
  return <aside className={message.urgent ? "bc-org-message is-urgent" : "bc-org-message"} role={message.urgent ? "alert" : "status"}>
    <NotificationOutlined aria-hidden="true" />
    <div>
      <p className="bc-org-message-from">{t("orgMessage.from")}</p>
      <strong>{message.title}</strong>
      {message.body && <p className="bc-org-message-body">{message.body}</p>}
      {message.buttonUrl && <a href={message.buttonUrl} target="_blank" rel="noopener noreferrer" onClick={() => void reportOrganisationMessage(message.id, "CLICKED")}>{message.buttonText}</a>}
    </div>
    <button type="button" aria-label={t("orgMessage.close")} onClick={close}><CloseOutlined aria-hidden="true" /></button>
  </aside>;
}
