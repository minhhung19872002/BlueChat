import { ClockCircleOutlined } from "@ant-design/icons";
import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import type { ScheduledPost } from "../../api/scheduledPosts";
import { PostMarks } from "./PostOptions";
import { fromLocalInput, localInput } from "../../format";
import { RichEditor, type MentionItem, type RichEditorHandle } from "../chat/RichEditor";
import "./ScheduledPosts.css";

const FAILED = 2;
/** A time offered when a post is first scheduled, and again when its own has passed. */
const AHEAD_MS = 60 * 60_000;

/** The time a date-and-time field holds on my clock (or an instant given), or null when it is empty or not in the future. */
function futureTime(value: string | Date): Date | null {
  const when = typeof value === "string" ? fromLocalInput(value) : value;
  return !Number.isNaN(when.getTime()) && when.getTime() > Date.now() ? when : null;
}

const escaped = (text: string) => text.split("\n").map((line) => `<p>${line.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;")}</p>`).join("");

/**
 * "Send later" for a channel compose box (T-986), as in a chat's (T-030): the clock shows a date and time, and the box then schedules what is
 * written instead of sending it.
 */
export function useSendLater(offered: boolean) {
  const { t } = useTranslation();
  const [on, setOn] = useState(false);
  const [at, setAt] = useState("");
  const [invalid, setInvalid] = useState(false);
  const active = offered && on;
  const open = () => { setAt((current) => futureTime(current) ? current : localInput(new Date(Date.now() + AHEAD_MS))); setInvalid(false); setOn(true); };
  const close = () => { setOn(false); setInvalid(false); };
  return {
    active,
    open: offered ? open : undefined,
    close,
    /** A refused one comes back into the box, which then still schedules: the next press must not send it at once. */
    keep: (scheduling: Promise<void>) => scheduling.catch((failure: unknown) => { open(); throw failure; }),
    error: active && invalid ? t("posts.scheduleTimeInvalid") : null,
    /** The chosen time as ISO text, null when sending at once; false (with a message) when the time will not do. */
    take: (): string | null | false => {
      if (!active) return null;
      const when = futureTime(at);
      setInvalid(!when);
      return when ? when.toISOString() : false;
    },
    button: offered ? <button type="button" className="bc-chat-action bc-post-format" aria-label={t("composer.sendLater")} title={t("composer.sendLater")} aria-pressed={active}
      onClick={() => active ? close() : open()}><ClockCircleOutlined aria-hidden="true" /></button> : null,
    field: active ? <label className="bc-post-later">{t("composer.sendAt")} <input type="datetime-local" value={at}
      onChange={(event) => { setAt(event.target.value); setInvalid(false); }} /></label> : null,
  };
}

interface ScheduledPostsProps {
  items: ScheduledPost[];
  formatTime: (iso: string) => string;
  mentionItems?: MentionItem[];
  /** Not offered where the person can no longer write. */
  onUpdate?: (id: string, subject: string | null, text: string, html: string | null, sendAt: string) => Promise<void>;
  onSendNow?: (id: string) => Promise<void>;
  onDelete: (id: string) => Promise<void>;
}

/** My scheduled posts and replies in a channel, seen only by me: change them, choose another time, send one now or delete it. */
export function ScheduledPosts({ items, ...actions }: ScheduledPostsProps) {
  const { t } = useTranslation();
  if (items.length === 0) return null;
  return <section className="bc-scheduled-posts" aria-label={t("posts.scheduled")}>
    <h3>{t("posts.scheduled")}</h3>
    <ul>{items.map((item) => <ScheduledRow key={item.id} item={item} {...actions} />)}</ul>
  </section>;
}

function ScheduledRow({ item, formatTime, mentionItems, onUpdate, onSendNow, onDelete }: Omit<ScheduledPostsProps, "items"> & { item: ScheduledPost }) {
  const { t } = useTranslation();
  const failed = item.status === FAILED;
  const [editing, setEditing] = useState(false);
  const [subject, setSubject] = useState("");
  const [body, setBody] = useState({ html: "", text: "" });
  const [at, setAt] = useState("");
  // The field shows minutes only; unless the person changes it, the exact time is kept.
  const original = useRef({ local: "", iso: "" });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const editor = useRef<RichEditorHandle>(null);
  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try { await action(); } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); } finally { setBusy(false); }
  };
  const start = () => {
    const iso = failed || Date.parse(item.sendAt) <= Date.now() ? new Date(Date.now() + AHEAD_MS).toISOString() : item.sendAt;
    original.current = { local: localInput(new Date(iso)), iso };
    setAt(original.current.local);
    setSubject(item.subject ?? "");
    setBody({ html: item.html ?? escaped(item.text), text: item.text });
    setError(null);
    setEditing(true);
  };
  const save = () => run(async () => {
    const when = futureTime(at === original.current.local ? new Date(original.current.iso) : at);
    if (!when) { setError(t("posts.scheduleTimeInvalid")); return; }
    await onUpdate!(item.id, item.postId ? null : subject.trim() || null, body.text.trim(), body.text.trim() ? body.html : null, when.toISOString());
    setEditing(false);
  });
  const what = item.postId ? t("posts.scheduledReply", { post: item.postTitle ?? "" }) : t(item.announcementColor ? "posts.announcement" : "posts.scheduledPost");
  const name = item.subject || item.text || item.files.map((file) => file.name).join(", ");
  return <li className={failed ? "is-failed" : undefined}>
    <p className="bc-scheduled-when"><strong>{t(failed ? "chat.scheduledFailed" : "chat.scheduledFor", { when: formatTime(item.sendAt) })}</strong> <span>{what}</span></p>
    {failed && item.failureReason && <p className="bc-scheduled-reason">{item.failureReason}</p>}
    {editing ? <form onSubmit={(event) => { event.preventDefault(); void save(); }}
      onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); setEditing(false); } }}>
      {!item.postId && <input aria-label={t(item.announcementColor ? "posts.headline" : "posts.subject")} placeholder={t(item.announcementColor ? "posts.headline" : "posts.subject")}
        value={subject} maxLength={200} onChange={(event) => setSubject(event.target.value)} />}
      <RichEditor ref={editor} autoFocus label={t("posts.scheduledText")} initialHtml={item.html ?? escaped(item.text)} mentionItems={mentionItems}
        onChange={(html, text) => setBody({ html, text })} />
      <label className="bc-post-later">{t("composer.sendAt")} <input type="datetime-local" value={at} onChange={(event) => setAt(event.target.value)} /></label>
      <div className="bc-scheduled-actions">
        <button type="submit" className="bc-people-primary" disabled={busy || (!body.text.trim() && item.files.length === 0) || (item.announcementColor !== null && !subject.trim())}>
          {t("posts.saveEdit")}</button>
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => setEditing(false)}>{t("posts.cancel")}</button>
      </div>
    </form> : <>
      <PostMarks importance={item.importance} limited={item.repliesLimited ? t("posts.repliesLimitedForMine") : null} />
      {item.subject && <p className="bc-scheduled-subject">{item.subject}</p>}
      {item.text && <p className="bc-scheduled-text">{item.text}</p>}
      {item.files.length > 0 && <p className="bc-scheduled-files">{item.files.map((file) => file.name).join(", ")}</p>}
      <div className="bc-scheduled-actions" role="group" aria-label={name}>
        {onUpdate && <button type="button" className="bc-chat-action" disabled={busy} onClick={start}>{t(failed ? "chat.scheduleAgain" : "posts.edit")}</button>}
        {onSendNow && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onSendNow(item.id))}>{t("posts.sendNow")}</button>}
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onDelete(item.id))}>{t("posts.delete")}</button>
      </div>
    </>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </li>;
}
