import { BookOutlined, DeleteOutlined, EditOutlined, PaperClipOutlined, PushpinOutlined, RollbackOutlined, SendOutlined, SmileOutlined, UndoOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { ChatMessageView } from "./ChatWorkspace";

/** Offered first when adding a reaction; any other single emoji can be added through the API. */
export const QUICK_REACTIONS = ["👍", "❤️", "😄", "🎉", "👀", "✅"] as const;

export interface MessageActions {
  onEdit?: (id: string, text: string) => void | Promise<void>;
  onDelete?: (id: string) => void | Promise<void>;
  onRestore?: (id: string) => void | Promise<void>;
  onReact?: (id: string, emoji: string, present: boolean) => void | Promise<void>;
  onReply?: (id: string) => void;
  onPin?: (id: string) => void | Promise<void>;
  onSave?: (id: string) => void | Promise<void>;
  onForward?: (id: string, targetConversationId: string) => void | Promise<void>;
  /** Chats a message can be forwarded to. */
  forwardTargets?: { id: string; title: string }[];
}

export function ChatMessageItem({ message, actions }: { message: ChatMessageView; actions: MessageActions }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<string | null>(null);
  const [picking, setPicking] = useState(false);
  const [forwarding, setForwarding] = useState(false);
  const { onEdit, onDelete, onRestore, onReact, onReply, onPin, onSave, onForward, forwardTargets = [] } = actions;

  if (message.system) return <p className="bc-chat-notice">{message.text}</p>;

  if (message.deleted) {
    return (
      <div className={`bc-chat-message is-deleted ${message.own ? "is-own" : ""}`}>
        <p>{t("chat.deleted")}</p>
        {message.own && onRestore && <button type="button" className="bc-chat-action" onClick={() => void onRestore(message.id)}><UndoOutlined aria-hidden="true" /> {t("chat.undo")}</button>}
      </div>
    );
  }

  const save = async () => {
    const text = draft?.trim();
    if (!text || !onEdit) return;
    await onEdit(message.id, text);
    setDraft(null);
  };

  return (
    <div className={`bc-chat-message ${message.own ? "is-own" : ""}`}>
      <strong>{message.author}</strong>
      {message.importance && <span className={`bc-chat-importance is-${message.importance}`}>{t(message.importance === "urgent" ? "chat.urgentLabel" : "chat.importantLabel")}</span>}
      {message.quote && <blockquote className="bc-chat-quote"><span>{message.quote.author}</span>{message.quote.deleted ? t("chat.deleted") : message.quote.text}</blockquote>}
      {draft === null ? <>
        {message.text && <p>{message.text}</p>}
        {message.edited && <span className="bc-chat-edited">{t("chat.edited")}</span>}
        {message.status && <span className={`bc-chat-status-mark is-${message.status}`}>{t(message.status === "seen" ? "chat.seen" : "chat.sent")}</span>}
      </> : <div className="bc-chat-edit">
        <textarea aria-label={t("chat.editLabel")} value={draft} onChange={(event) => setDraft(event.target.value)}
          onKeyDown={(event) => { if (event.key === "Escape") setDraft(null); if (event.key === "Enter" && !event.shiftKey) { event.preventDefault(); void save(); } }} />
        <button type="button" className="bc-chat-action" onClick={() => void save()}>{t("chat.save")}</button>
        <button type="button" className="bc-chat-action" onClick={() => setDraft(null)}>{t("chat.cancel")}</button>
      </div>}
      {message.forwarded?.map((copy, index) => (
        <figure className="bc-chat-forwarded" key={index}><figcaption>{t("chat.forwardedFrom", { author: copy.author })}</figcaption><p>{copy.text}</p></figure>
      ))}
      {message.files.map((file, index) => <p key={`${file}-${index}`}><PaperClipOutlined aria-hidden="true" /> {file}</p>)}
      {(message.reactions?.length ?? 0) > 0 && <div className="bc-chat-reactions">
        {message.reactions!.map((reaction) => (
          <button key={reaction.emoji} type="button" className="bc-chat-reaction" aria-pressed={reaction.mine}
            aria-label={t("chat.reactionLabel", { emoji: reaction.emoji, count: reaction.count })}
            disabled={!onReact} onClick={() => void onReact?.(message.id, reaction.emoji, !reaction.mine)}>
            {reaction.emoji} {reaction.count}
          </button>
        ))}
      </div>}
      {draft === null && <div className="bc-chat-actions">
        {onReact && <button type="button" className="bc-chat-action" aria-expanded={picking} aria-label={t("chat.addReaction")} onClick={() => setPicking((open) => !open)}><SmileOutlined aria-hidden="true" /></button>}
        {onReply && <button type="button" className="bc-chat-action" aria-label={t("chat.reply")} onClick={() => onReply(message.id)}><RollbackOutlined aria-hidden="true" /></button>}
        {onForward && forwardTargets.length > 0 && <button type="button" className="bc-chat-action" aria-expanded={forwarding} aria-label={t("chat.forward")} onClick={() => setForwarding((open) => !open)}><SendOutlined aria-hidden="true" /></button>}
        {onPin && <button type="button" className="bc-chat-action" aria-label={t("chat.pinMessage")} onClick={() => void onPin(message.id)}><PushpinOutlined aria-hidden="true" /></button>}
        {onSave && <button type="button" className="bc-chat-action" aria-label={t("chat.saveMessage")} onClick={() => void onSave(message.id)}><BookOutlined aria-hidden="true" /></button>}
        {message.own && onEdit && <button type="button" className="bc-chat-action" aria-label={t("chat.edit")} onClick={() => setDraft(message.text)}><EditOutlined aria-hidden="true" /></button>}
        {message.own && onDelete && <button type="button" className="bc-chat-action" aria-label={t("chat.delete")} onClick={() => void onDelete(message.id)}><DeleteOutlined aria-hidden="true" /></button>}
      </div>}
      {forwarding && onForward && <div className="bc-chat-menu bc-chat-forward-menu" role="menu" aria-label={t("chat.forwardTo")}>
        {forwardTargets.map((target) => (
          <button key={target.id} type="button" role="menuitem" onClick={() => { setForwarding(false); void onForward(message.id, target.id); }}>{target.title}</button>
        ))}
      </div>}
      {picking && onReact && <div className="bc-chat-reaction-picker" role="group" aria-label={t("chat.addReaction")}>
        {QUICK_REACTIONS.map((emoji) => (
          <button key={emoji} type="button" className="bc-chat-reaction" aria-label={t("chat.reactWith", { emoji })}
            onClick={() => { setPicking(false); void onReact(message.id, emoji, true); }}>{emoji}</button>
        ))}
      </div>}
    </div>
  );
}
