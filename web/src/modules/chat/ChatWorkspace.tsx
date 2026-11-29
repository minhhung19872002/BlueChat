import { ArrowLeftOutlined, MessageOutlined, SearchOutlined } from "@ant-design/icons";
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ChatComposer, type ComposedMessage } from "./ChatComposer";
import { ChatMessageItem, type MessageActions } from "./ChatMessageItem";
import "./ChatWorkspace.css";

export interface ConversationSummary { id: string; title: string; subtitle?: string; readOnlyNotice?: string }
/** A system view is a centred notice (people added, removed, chat renamed) without an author. */
export interface ReactionView { emoji: string; count: number; mine: boolean }
export interface ChatMessageView {
  id: string; author: string; text: string; files: string[]; own: boolean;
  system?: boolean; edited?: boolean; deleted?: boolean; reactions?: ReactionView[];
}

interface ChatWorkspaceProps extends MessageActions {
  conversations: ConversationSummary[];
  selectedId: string | null;
  messages: ChatMessageView[];
  onSelect?: (id: string) => void;
  onSend?: (message: ComposedMessage) => void | Promise<void>;
  onTyping?: () => void | Promise<void>;
  unavailable?: boolean;
  loading?: boolean;
  attachmentsEnabled?: boolean;
  typingText?: string;
  previewHint?: string;
}

/** Presentation and interaction only: callers supply conversations, messages and delivery. */
export function ChatWorkspace({ conversations, selectedId, messages, onSelect, onSend, onTyping, onEdit, onDelete, onRestore, onReact, unavailable = false, loading = false, attachmentsEnabled = true, typingText, previewHint }: ChatWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const [filter, setFilter] = useState("");
  const [mobileThread, setMobileThread] = useState(Boolean(selectedId));
  const threadBody = useRef<HTMLDivElement>(null);
  const nearBottom = useRef(true);
  const previousSelection = useRef(selectedId);
  const selected = conversations.find((conversation) => conversation.id === selectedId);
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const readOnly = Boolean(selected?.readOnlyNotice);
  const actions: MessageActions = readOnly ? {} : { onEdit, onDelete, onRestore, onReact };
  const visible = conversations.filter((conversation) => conversation.title.toLocaleLowerCase(i18n.language).includes(query));

  useEffect(() => {
    if (selectedId) setMobileThread(true);
  }, [selectedId]);

  useLayoutEffect(() => {
    const body = threadBody.current;
    const changedConversation = previousSelection.current !== selectedId;
    previousSelection.current = selectedId;
    if (body && (changedConversation || nearBottom.current)) body.scrollTop = body.scrollHeight;
    if (changedConversation) nearBottom.current = true;
  }, [selectedId, messages]);

  return (
    <div className={`bc-chat ${mobileThread && selected ? "bc-chat-thread-open" : ""}`}>
      <aside className="bc-chat-list" aria-label={t("chat.listLabel")}>
        <span className="bc-chat-eyebrow">{t("chat.workspace")}</span>
        <h1>{t("nav.chat")}</h1>
        {!unavailable && <label className="bc-chat-search"><SearchOutlined aria-hidden="true" /><span className="bc-chat-sr">{t("chat.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("chat.search")} /></label>}
        {unavailable ? <p className="bc-chat-status">{t("chat.unavailable")}</p> : <>
          <div className="bc-chat-section-label">{t("chat.conversations")}</div>
          {loading ? <p className="bc-chat-status">{t("app.loading")}</p> : visible.length === 0 ? <p className="bc-chat-status">{query ? t("chat.noResults") : t("empty.chat.title")}</p> : visible.map((conversation) => (
            <button key={conversation.id} type="button" className={`bc-chat-conversation ${selectedId === conversation.id ? "is-selected" : ""}`} onClick={() => { onSelect?.(conversation.id); setMobileThread(true); }} aria-current={selectedId === conversation.id ? "true" : undefined}>
              <span className="bc-chat-avatar"><MessageOutlined aria-hidden="true" /></span><span className="bc-chat-conversation-copy"><strong>{conversation.title}</strong>{conversation.subtitle && <span>{conversation.subtitle}</span>}</span>
            </button>
          ))}
        </>}
      </aside>
      <section className="bc-chat-thread" aria-label={selected?.title ?? t("shell.content")}>
        {selected ? <>
          <header className="bc-chat-thread-header"><button type="button" className="bc-chat-back" aria-label={t("chat.back")} onClick={() => setMobileThread(false)}><ArrowLeftOutlined aria-hidden="true" /></button><span className="bc-chat-avatar"><MessageOutlined aria-hidden="true" /></span><div><h2>{selected.title}</h2>{selected.subtitle && <p>{selected.subtitle}</p>}</div></header>
          <div className="bc-chat-thread-body" ref={threadBody} onScroll={(event) => { const body = event.currentTarget; nearBottom.current = body.scrollHeight - body.scrollTop - body.clientHeight < 80; }} aria-live="polite">
            {messages.length === 0 ? <div className="bc-chat-intro"><span className="bc-chat-intro-icon"><MessageOutlined aria-hidden="true" /></span><h3>{t("chat.startTitle")}</h3><p>{t("chat.startBody")}</p></div> : <div className="bc-chat-messages">{messages.map((message) => <ChatMessageItem key={message.id} message={message} actions={actions} />)}</div>}
          </div>
          {typingText && <p aria-live="polite">{typingText}</p>}
          {selected.readOnlyNotice ? <p className="bc-chat-readonly" role="status">{selected.readOnlyNotice}</p> : onSend && <ChatComposer key={selected.id} hint={previewHint} attachmentsEnabled={attachmentsEnabled} onSend={onSend} onTyping={onTyping} />}
        </> : <div className="bc-chat-no-selection"><span className="bc-chat-intro-icon"><MessageOutlined aria-hidden="true" /></span><h2>{unavailable ? t("chat.unavailableTitle") : loading ? t("app.loading") : t("chat.selectTitle")}</h2><p>{unavailable ? t("chat.unavailable") : loading ? t("app.loading") : t("chat.selectBody")}</p></div>}
      </section>
    </div>
  );
}
