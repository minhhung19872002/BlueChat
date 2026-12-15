import { CloseOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { cleanComment, MAX_COMMENT, type CommentLine } from "./callConnection";

/**
 * A town hall's attendee chat (T-647; Microsoft Learn "Manage chat for Teams events", updated 2026-11-07, read 2026-12-15): "up to 200
 * characters of text and emojis", no mentions, replies, reactions, pictures, files or formatting; "only the last 200 messages"; "available
 * only during the event". A hidden attendee's name reads as "Attendee".
 */
export function CommentsPanel({ comments, selfId, canWrite, onSend, onClose }: {
  comments: CommentLine[]; selfId: string; canWrite: boolean; onSend: (text: string) => boolean; onClose: () => void;
}) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const left = MAX_COMMENT - Array.from(text).length;
  const send = () => { if (cleanComment(text) && onSend(text)) setText(""); };
  return <aside className="bc-call-chat bc-call-comments" aria-label={t("call.comments")}>
    <header><h2>{t("call.comments")}</h2>
      <button type="button" aria-label={t("call.commentsClose")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    {comments.length === 0 && <p className="bc-call-comments-empty">{t("call.commentsEmpty")}</p>}
    <ol className="bc-call-rtt-feed" aria-live="polite">
      {comments.map((comment) => <li key={comment.id}>
        <strong>{comment.participant === selfId ? t("call.rttYou") : comment.name || t("call.commentsAttendee")}</strong> {comment.text}
      </li>)}
    </ol>
    {canWrite && <form className="bc-call-comments-form" onSubmit={(event) => { event.preventDefault(); send(); }}>
      <input aria-label={t("call.commentsWrite")} placeholder={t("call.commentsWrite")} value={text}
        onChange={(event) => setText(Array.from(event.target.value.replace(/[\r\n]+/g, " ")).slice(0, MAX_COMMENT).join(""))} />
      <small aria-live="polite">{t("call.commentsLeft", { count: left })}</small>
      <button type="submit" className="bc-primary" disabled={!cleanComment(text)}>{t("call.commentsSend")}</button>
    </form>}
  </aside>;
}
