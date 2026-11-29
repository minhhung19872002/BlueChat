import { MessageOutlined, SendOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import type { ChatMessage } from "../../api/types";
import { SafeHtml } from "../chat/SafeHtml";
import "./ChannelPosts.css";

export interface ChannelPostView {
  postId: string;
  subject: string | null;
  post: ChatMessage;
  replyCount: number;
  replies: ChatMessage[];
}

interface ChannelPostsProps {
  posts: ChannelPostView[];
  loading: boolean;
  /** Display name of a sender. */
  nameOf: (userId: string) => string;
  formatTime: (iso: string) => string;
  canPost: boolean;
  onPost: (subject: string | null, text: string) => Promise<void>;
  onReply: (postId: string, text: string) => Promise<void>;
  /** Loads every reply of a post; the post's view then lists them all. */
  onShowAllReplies: (postId: string) => void;
  newestFirst: boolean;
  onOrderChange: (newestFirst: boolean) => void;
}

function Body({ message }: { message: ChatMessage }) {
  const { t } = useTranslation();
  if (message.isDeleted) return <p className="bc-post-deleted">{t("posts.deleted")}</p>;
  return message.bodyHtml ? <SafeHtml className="bc-post-body" html={message.bodyHtml} /> : <p className="bc-post-body">{message.bodyText}</p>;
}

function Byline({ message, nameOf, formatTime }: { message: ChatMessage; nameOf: (id: string) => string; formatTime: (iso: string) => string }) {
  const { t } = useTranslation();
  return <p className="bc-post-byline"><strong>{nameOf(message.senderId)}</strong> <time dateTime={message.sentAt}>{formatTime(message.sentAt)}</time>
    {message.editedAt && !message.isDeleted && <span> · {t("chat.edited")}</span>}</p>;
}

function useSend(action: (text: string) => Promise<void>) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const send = async (text: string) => {
    setError(null);
    setBusy(true);
    try { await action(text); return true; } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); return false; } finally { setBusy(false); }
  };
  return { error, busy, send };
}

function ReplyBox({ postId, onReply }: { postId: string; onReply: (postId: string, text: string) => Promise<void> }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [text, setText] = useState("");
  const { error, busy, send } = useSend((value) => onReply(postId, value));
  if (!open) return <button type="button" className="bc-post-reply-link" onClick={() => setOpen(true)}>{t("posts.reply")}</button>;
  return <form className="bc-post-reply" onSubmit={(event) => { event.preventDefault(); void send(text.trim()).then((sent) => { if (sent) setText(""); }); }}>
    <textarea aria-label={t("posts.replyLabel")} placeholder={t("posts.replyLabel")} value={text} autoFocus onChange={(event) => setText(event.target.value)}
      onKeyDown={(event) => { if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) event.currentTarget.form?.requestSubmit(); }} />
    <button type="submit" className="bc-people-primary" disabled={busy || !text.trim()} aria-label={t("posts.sendReply")}><SendOutlined aria-hidden="true" /></button>
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </form>;
}

/** A channel in the posts layout: start a post with an optional subject, read posts with their newest replies, reply. */
export function ChannelPosts({ posts, loading, nameOf, formatTime, canPost, onPost, onReply, onShowAllReplies, newestFirst, onOrderChange }: ChannelPostsProps) {
  const { t } = useTranslation();
  const [composing, setComposing] = useState(false);
  const [subject, setSubject] = useState("");
  const [text, setText] = useState("");
  const { error, busy, send } = useSend((value) => onPost(subject.trim() || null, value));
  const ordered = newestFirst ? posts : [...posts].reverse();
  const composer = canPost && (composing
    ? <form className="bc-post-new" aria-label={t("posts.new")} onSubmit={(event) => {
      event.preventDefault();
      void send(text.trim()).then((sent) => { if (sent) { setSubject(""); setText(""); setComposing(false); } });
    }}>
      <input aria-label={t("posts.subject")} placeholder={t("posts.subject")} value={subject} maxLength={200} onChange={(event) => setSubject(event.target.value)} />
      <textarea aria-label={t("posts.message")} placeholder={t("posts.message")} value={text} onChange={(event) => setText(event.target.value)}
        onKeyDown={(event) => { if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) event.currentTarget.form?.requestSubmit(); }} />
      <div className="bc-post-new-actions">
        <button type="button" className="bc-chat-action" onClick={() => setComposing(false)}>{t("posts.cancel")}</button>
        <button type="submit" className="bc-people-primary" disabled={busy || !text.trim()}>{t("posts.publish")}</button>
      </div>
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </form>
    : <button type="button" className="bc-post-start" onClick={() => setComposing(true)}><MessageOutlined aria-hidden="true" />{t("posts.start")}</button>);
  return <div className="bc-posts">
    <div className="bc-posts-toolbar">
      <label>{t("posts.order")} <select value={newestFirst ? "top" : "bottom"} onChange={(event) => onOrderChange(event.target.value === "top")}>
        <option value="top">{t("posts.newestTop")}</option><option value="bottom">{t("posts.newestBottom")}</option>
      </select></label>
    </div>
    {newestFirst && composer}
    {loading ? <p className="bc-teams-status">{t("app.loading")}</p> : posts.length === 0 ? <div className="bc-teams-empty"><h3>{t("posts.emptyTitle")}</h3><p>{t("posts.emptyBody")}</p></div>
      : <ol className="bc-post-list">{ordered.map((item) => <li key={item.postId}>
        <article className="bc-post" aria-label={item.subject ?? t("posts.untitled", { name: nameOf(item.post.senderId) })}>
          {item.subject && <h3>{item.subject}</h3>}
          <Byline message={item.post} nameOf={nameOf} formatTime={formatTime} />
          <Body message={item.post} />
          {item.post.reactions.length > 0 && <p className="bc-post-reactions">{item.post.reactions.map((reaction) => `${reaction.emoji} ${reaction.userIds.length}`).join("  ")}</p>}
          {item.replyCount > item.replies.filter((reply) => !reply.isDeleted).length && <button type="button" className="bc-post-reply-link" onClick={() => onShowAllReplies(item.postId)}>
            {t("posts.showReplies", { count: item.replyCount })}</button>}
          {item.replies.length > 0 && <ul className="bc-post-replies" aria-label={t("posts.replies")}>{item.replies.map((reply) => <li key={reply.id}>
            <Byline message={reply} nameOf={nameOf} formatTime={formatTime} /><Body message={reply} />
          </li>)}</ul>}
          {canPost && <ReplyBox postId={item.postId} onReply={onReply} />}
        </article>
      </li>)}</ol>}
    {!newestFirst && composer}
  </div>;
}
