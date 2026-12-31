import { ForwardedCopies } from "./ForwardedCopies";
import { BookOutlined, DeleteOutlined, EditOutlined, PaperClipOutlined, PushpinOutlined, RollbackOutlined, SendOutlined, SmileOutlined, UndoOutlined, LinkOutlined } from "@ant-design/icons";
import { ReadingView } from "./ReadingView";
import { PersonName } from "../../presence/PersonCard";
import { PersonFace } from "../../presence/PersonPhoto";
import { lazy, Suspense, useRef, useState, useEffect, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";
import { formatDateTime, formatMessageTime } from "../../format";
import { intoView } from "./intoView";
import { PreviewImage } from "./PreviewImage";
import { EmojiPicker, withTone } from "./EmojiPicker";
import { EmojiGlyph } from "./EmojiGlyph";
import { ReactorsCard } from "./ReactorsCard";
import { useSession } from "../../store/session";
import { named } from "../../layout/iconTips";
import { effectiveShortcuts, shortcutKey } from "./messageShortcuts";
import type { ChatMessageView } from "./ChatWorkspace";
import { RichEditor, type MentionItem } from "./RichEditor";
import { SafeHtml } from "./SafeHtml";
import { AttachmentList } from "./Attachments";
import { PollCard } from "./PollCard";
import { AdaptiveCard, type CardAction } from "./AdaptiveCard";
import { RemindMe } from "./RemindMe";
import { ReportMessage } from "./ReportMessage";
import { TrustBadge } from "./TrustBadge";
import { RoomCheckInButton } from "../calendar/RoomCheckIn";
// Loaded only for a recording notice (T-887): it brings the API client along.
const RecordingExpiryNote = lazy(() => import("./RecordingExpiryNote").then((m) => ({ default: m.RecordingExpiryNote })));

/** Offered first when adding a reaction; any other single emoji can be added through the API. */
export const QUICK_REACTIONS = ["👍", "❤️", "😄", "🎉", "👀", "✅"] as const;
export const MAX_QUICK_REACTIONS = 6;

/** The quick reactions offered first: the ones I chose in Settings (T-427), or BlueChat's own six, in my skin tone (T-430). */
export function useQuickReactions(): readonly string[] {
  const mine = useSession((state) => state.settings?.quickReactions);
  const tone = useSession((state) => state.settings?.skinTone ?? 0);
  const base = mine?.length ? mine : QUICK_REACTIONS;
  const [toned, setToned] = useState<{ base: readonly string[]; tone: number; list: readonly string[] } | null>(null);
  useEffect(() => {
    if (tone === 0) return;
    let live = true;
    void withTone(base, tone).then((list) => { if (live) setToned({ base, tone, list }); });
    return () => { live = false; };
  }, [base, tone]);
  return tone !== 0 && toned?.base === base && toned.tone === tone ? toned.list : base;
}

/** Names of who reacted for a reaction's tooltip: the first ten, then how many more (T-425). */
export function reactorNames(people: string[] | undefined, more: (count: number) => string): string | undefined {
  if (!people?.length) return undefined;
  return people.length > 10 ? `${people.slice(0, 10).join(", ")} ${more(people.length - 10)}` : people.join(", ");
}

export interface MessageActions {
  /** "Run a workflow" on a message (T-914), drawn by the page so that this file stays free of the API client. */
  workflowsOn?: (messageId: string) => ReactNode;
  onEdit?: (id: string, text: string, html: string, importance?: number) => void | Promise<void>;
  onDelete?: (id: string) => void | Promise<void>;
  onRestore?: (id: string) => void | Promise<void>;
  onReact?: (id: string, emoji: string, present: boolean) => void | Promise<void>;
  onReply?: (id: string) => void;
  onPin?: (id: string) => void | Promise<void>;
  onSave?: (id: string) => void | Promise<void>;
  /** Starts choosing messages to forward, with this one chosen. */
  onStartForward?: (id: string) => void;
  mentionItems?: MentionItem[];
  /** Names of the people who have read one of the user's own messages ("Read by"). */
  onReadBy?: (id: string) => Promise<string[]>;
  /** An Action.Execute / Action.Submit on a bot's card in this message (T-212). */
  onCardAction?: (id: string, action: CardAction) => Promise<unknown>;
  /** "Remind me" on messages (T-046): sets the reminder and answers its due time. */
  onRemind?: (id: string, at: Date) => Promise<{ dueAt: string }>;
  /** Reports someone else's message as suspicious (T-324). */
  onReport?: (id: string, reason: "spam" | "phishing" | "harmful" | "other", note: string) => Promise<unknown>;
  /** "Copy link" (T-354): puts a link that opens the chat at this message on the clipboard. */
  onCopyLink?: (id: string) => Promise<unknown>;
  /** Deleting a bot's message, as my messaging policy allows (T-631). */
  onDeleteBot?: (id: string) => void | Promise<void>;
  /** Deleting someone else's message as a supervisor (T-674). */
  onDeleteAny?: (id: string) => void | Promise<void>;
}

export function ChatMessageItem({ message, actions }: { message: ChatMessageView; actions: MessageActions }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<string | null>(null);
  const edited = useRef({ html: "", text: "" });
  const [editImportance, setEditImportance] = useState(0);
  const [picking, setPicking] = useState(false);
  const { onEdit, onDelete, onRestore, onReact, onReply, onPin, onSave, onStartForward, mentionItems, onReadBy } = actions;
  const [readers, setReaders] = useState<string[] | null>(null);
  const [allEmoji, setAllEmoji] = useState(false);

  // The reaction picker opened from the keyboard (Ctrl+Alt+R, T-403) takes the focus on its first emoji.
  const pickerOpenedByKey = useRef(false);
  const quick = useQuickReactions();
  const picker = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (picking) intoView(picker.current);
    if (picking && pickerOpenedByKey.current) picker.current?.querySelector<HTMLElement>("button")?.focus();
    if (!picking) pickerOpenedByKey.current = false;
  }, [picking]);
  const root = useRef<HTMLDivElement>(null);
  const [editFailed, setEditFailed] = useState(false);
  // My single-character shortcuts (T-536), over BlueChat's defaults.
  const keys = effectiveShortcuts(useSession((state) => state.settings?.messageShortcuts));
  if (message.system) return <p className="bc-chat-notice">{message.text}{message.sentAt && <> <MessageTime at={message.sentAt} /></>}{message.link && <> <Link to={message.link.href}>{message.link.label}</Link></>}
    {message.link?.recordingId && <Suspense fallback={null}><RecordingExpiryNote recordingId={message.link.recordingId} /></Suspense>}
    {message.roomCheckIn && <> <RoomCheckInButton {...message.roomCheckIn} /></>}</p>;

  if (message.deleted) {
    return (
      <div className={`bc-chat-message is-deleted ${message.own ? "is-own" : ""}`}>
        <p>{t(message.purged ? "chat.purged" : "chat.deleted")}</p>
        {message.own && onRestore && !message.purged && <button type="button" className="bc-chat-action" onClick={() => void onRestore(message.id)}><UndoOutlined aria-hidden="true" /> {t("chat.undo")}</button>}
      </div>
    );
  }

  const startEditing = () => {
    const html = message.html ?? escapeText(message.text);
    edited.current = { html, text: message.text };
    setEditImportance(message.importance === "important" ? 1 : 0);
    setDraft(html);
  };
  // The keyboard goes into the editor and, once it closes, back to the message (BUG-176).
  const stopEditing = () => {
    // Someone who went on writing elsewhere while the change was being saved stays there.
    if (root.current?.contains(document.activeElement)) root.current.focus();
    setDraft(null);
    setEditFailed(false);
  };
  const save = async () => {
    const { html, text } = edited.current;
    if (!text.trim() || !onEdit) return;
    setEditFailed(false);
    // Urgent reminders start only when sending, so an edit chooses between standard and important.
    try {
      await onEdit(message.id, text.trim(), html, message.importance === "urgent" ? undefined : editImportance);
      stopEditing();
    } catch { setEditFailed(true); }
  };

  // Single-key shortcuts on a message that has keyboard focus (T-327; Microsoft Support "What's new in Microsoft Teams", August-September
  // 2026, read 2026-12-13: "single-character shortcuts" for editing, deleting and replying). Only when the message itself has focus, so
  // typing in its controls or the editor is never caught; the arrows move between messages.
  const onKey = (event: React.KeyboardEvent<HTMLDivElement>) => {
    if (event.target !== event.currentTarget || event.ctrlKey || event.metaKey || event.altKey) return;
    const key = event.key.startsWith("Arrow") ? event.key : shortcutKey(event.key);
    const is = (action: keyof typeof keys) => key !== null && keys[action] === key;
    const run = is("reply") && onReply ? () => onReply(message.id)
      : is("edit") && message.own && onEdit && !message.card ? startEditing
      : is("delete") && message.own && onDelete ? () => void onDelete(message.id)
      : is("save") && onSave ? () => void onSave(message.id)
      : is("forward") && onStartForward ? () => onStartForward(message.id)
      : key === "ArrowUp" || key === "ArrowDown" ? () => {
        const all = [...(event.currentTarget.closest("[role=log], ul, ol, section") ?? document).querySelectorAll<HTMLElement>(".bc-chat-message[tabindex]")];
        all[all.indexOf(event.currentTarget) + (key === "ArrowUp" ? -1 : 1)]?.focus();
      } : null;
    if (!run) return;
    event.preventDefault();
    run();
  };

  return (
    <div ref={root} className={`bc-chat-message ${message.own ? "is-own" : ""}`} tabIndex={0} onKeyDown={onKey}
      aria-keyshortcuts={[...Object.values(keys).filter(Boolean).map((key) => key === "Delete" ? key : key.toUpperCase()), "ArrowUp", "ArrowDown"].join(" ")}>
      {!message.own && !message.byApp && <PersonFace userId={message.authorId} name={message.author} />}<PersonName userId={message.authorId} name={message.author} />{message.authorTrust && <> <TrustBadge kind={message.authorTrust} /></>}{message.guest && <span className="bc-msg-via">{t("chat.noAccount")}</span>}{message.via && <span className="bc-msg-via">{message.byApp ? t("chat.appBadge") : t("chat.via", { app: message.via })}</span>}
      {message.sentAt && <MessageTime at={message.sentAt} />}
      {message.importance && <span className={`bc-chat-importance is-${message.importance}`}>{t(message.importance === "urgent" ? "chat.urgentLabel" : "chat.importantLabel")}</span>}
      {message.quote && <blockquote className="bc-chat-quote"><span>{message.quote.author}</span>{message.quote.deleted ? t("chat.deleted") : message.quote.text}</blockquote>}
      {draft === null ? <>
        {message.card && !message.deleted ? <AdaptiveCard card={message.card}
          onAction={actions.onCardAction ? (action) => actions.onCardAction!(message.id, action) : undefined} />
          : message.html ? <SafeHtml className="bc-message-body" html={message.html} /> : message.text && <p>{message.text}</p>}
        {message.edited && <span className="bc-chat-edited">{t("chat.edited")}</span>}
      </> : <div ref={intoView} className="bc-chat-edit" onKeyDown={(event) => { if (event.key === "Escape") stopEditing(); }}>
        <RichEditor autoFocus enterSends label={t("chat.editLabel")} initialHtml={draft} mentionItems={mentionItems}
          onChange={(html, text) => { edited.current = { html, text }; }} onSubmit={() => void save()} />
        {message.importance !== "urgent" && <select className="bc-composer-importance" aria-label={t("composer.importance")} value={editImportance}
          onChange={(event) => setEditImportance(Number(event.target.value))}>
          <option value={0}>{t("composer.standard")}</option>
          <option value={1}>{t("composer.important")}</option>
        </select>}
        <button type="button" className="bc-chat-action" onClick={() => void save()}>{t("chat.save")}</button>
        <button type="button" className="bc-chat-action" onClick={stopEditing}>{t("chat.cancel")}</button>
        {editFailed && <p className="bc-composer-error" role="alert">{t("chat.editFailed")}</p>}
      </div>}
      {message.preview && <a className="bc-link-preview" href={message.preview.url} target="_blank" rel="noopener noreferrer nofollow">
        {message.preview.image && <PreviewImage {...message.preview.image} />}
        {message.preview.siteName && <span className="bc-link-preview-site">{message.preview.siteName}</span>}
        {message.preview.title && <strong>{message.preview.title}</strong>}
        {message.preview.description && <span>{message.preview.description}</span>}
      </a>}
      {message.forwarded && <ForwardedCopies copies={message.forwarded} />}
      {message.files.map((file, index) => <p key={`${file}-${index}`}><PaperClipOutlined aria-hidden="true" /> {file}</p>)}
      {(message.attachments?.length ?? 0) > 0 && <AttachmentList attachments={message.attachments!} screenQr={message.authorTrust !== undefined} editAltText={message.own && !message.system}
        onCopyLink={actions.onCopyLink && !message.system ? () => actions.onCopyLink!(message.id) : undefined} />}
      {message.poll && !message.deleted && <PollCard poll={message.poll} />}
      {(message.reactions?.length ?? 0) > 0 && <div className="bc-chat-reactions">
        {message.reactions!.map((reaction) => {
          const who = reactorNames(reaction.people, (count) => t("chat.reactionMore", { count }));
          const label = t("chat.reactionLabel", { emoji: reaction.emoji, count: reaction.count });
          return (
          <ReactorsCard key={reaction.emoji} emoji={reaction.emoji} people={reaction.people ?? []} ids={reaction.ids}>
          <button type="button" className="bc-chat-reaction" aria-pressed={reaction.mine}
            aria-label={who ? t("chat.reactionWho", { label, names: who }) : label}
            disabled={!onReact} onClick={() => void onReact?.(message.id, reaction.emoji, !reaction.mine)}>
            <EmojiGlyph value={reaction.emoji} /> {reaction.count}
          </button></ReactorsCard>);
        })}
      </div>}
      {/* The last line of the message, under what was forwarded, its files and its reactions. */}
      {draft === null && <>
        {message.status && (onReadBy
          ? <button type="button" className={`bc-chat-status-mark is-${message.status}`} aria-expanded={readers !== null}
              onClick={() => { if (readers) setReaders(null); else void onReadBy(message.id).then(setReaders).catch(() => setReaders([])); }}>
              {t(message.status === "seen" ? "chat.seen" : "chat.sent")}</button>
          : <span className={`bc-chat-status-mark is-${message.status}`}>{t(message.status === "seen" ? "chat.seen" : "chat.sent")}</span>)}
        {readers && <span className="bc-chat-edited" role="status">{readers.length ? t("chat.readBy", { names: readers.join(", ") }) : t("chat.readByNone")}</span>}
      </>}
      {draft === null && <div className="bc-chat-actions">
        {onReact && <button type="button" className="bc-chat-action" data-action="react" aria-expanded={picking} {...named(t("chat.addReaction"))}
          onClick={(event) => { pickerOpenedByKey.current = event.detail === 0; setPicking((open) => !open); }}><SmileOutlined aria-hidden="true" /></button>}
        {onReply && <button type="button" className="bc-chat-action" data-action="reply" {...named(t("chat.reply"), keys.reply)} onClick={() => onReply(message.id)}><RollbackOutlined aria-hidden="true" /></button>}
        {onStartForward && <button type="button" className="bc-chat-action" {...named(t("chat.forward"), keys.forward)} onClick={() => onStartForward(message.id)}><SendOutlined aria-hidden="true" /></button>}
        {onPin && <button type="button" className="bc-chat-action" {...named(t("chat.pinMessage"))} onClick={() => void onPin(message.id)}><PushpinOutlined aria-hidden="true" /></button>}
        {onSave && <button type="button" className="bc-chat-action" {...named(t("chat.saveMessage"), keys.save)} onClick={() => void onSave(message.id)}><BookOutlined aria-hidden="true" /></button>}
        {!message.system && !message.deleted && message.text.trim() !== "" && <ReadingView author={message.author} text={message.text} />}
        {actions.onCopyLink && !message.system && <CopyMessageLink onCopy={() => actions.onCopyLink!(message.id)} />}
        {actions.onRemind && !message.poll && <RemindMe onSet={(at) => actions.onRemind!(message.id, at)} />}
        {!message.system && actions.workflowsOn?.(message.id)}
        {actions.onReport && !message.own && !message.system && <ReportMessage onReport={(reason, note) => actions.onReport!(message.id, reason, note)} />}
        {message.own && onEdit && <button type="button" className="bc-chat-action" {...named(t("chat.edit"), message.card ? "" : keys.edit)} onClick={startEditing}><EditOutlined aria-hidden="true" /></button>}
        {message.own && onDelete && <button type="button" className="bc-chat-action" {...named(t("chat.delete"), keys.delete)} onClick={() => void onDelete(message.id)}><DeleteOutlined aria-hidden="true" /></button>}
        {!message.own && message.byApp && !message.deleted && actions.onDeleteBot && <button type="button" className="bc-chat-action" {...named(t("chat.delete"))}
          onClick={() => void actions.onDeleteBot!(message.id)}><DeleteOutlined aria-hidden="true" /></button>}
        {!message.own && !message.system && !message.deleted && !(message.byApp && actions.onDeleteBot) && actions.onDeleteAny
          && <button type="button" className="bc-chat-action" {...named(t("chat.delete"))}
            onClick={() => void actions.onDeleteAny!(message.id)}><DeleteOutlined aria-hidden="true" /></button>}
      </div>}
      {picking && onReact && <div ref={picker} className="bc-chat-reaction-picker" role="group" aria-label={t("chat.addReaction")}>
        {quick.map((emoji) => (
          <button key={emoji} type="button" className="bc-chat-reaction" aria-label={t("chat.reactWith", { emoji })}
            onClick={() => { setPicking(false); void onReact(message.id, emoji, true); }}><EmojiGlyph value={emoji} /></button>
        ))}
        <button type="button" className="bc-chat-reaction" aria-expanded={allEmoji} onClick={() => setAllEmoji((open) => !open)}>{t("chat.moreReactions")}</button>
        <button type="button" className="bc-chat-reaction" onClick={() => { setPicking(false); window.dispatchEvent(new Event("bc:customize-reactions")); }}>{t("chat.customizeReactions")}</button>
      </div>}
      {picking && onReact && allEmoji && <EmojiPicker custom label={t("chat.addReaction")} onClose={() => setAllEmoji(false)}
        onPick={(emoji) => { setAllEmoji(false); setPicking(false); void onReact(message.id, emoji, true); }} />}
    </div>
  );
}

/** When a message was written, in the reader's language and time zone; the full date shows on hover (BUG-315). */
export function MessageTime({ at }: { at: string }) {
  const { i18n } = useTranslation();
  const settings = { timeZone: useSession((state) => state.settings?.timeZone ?? null), hourCycle: useSession((state) => state.settings?.hourCycle ?? null) };
  const date = new Date(at);
  if (Number.isNaN(date.getTime())) return null;
  return <time className="bc-chat-time" dateTime={at} title={formatDateTime(date, i18n.language, settings)}>{formatMessageTime(date, i18n.language, settings)}</time>;
}

function escapeText(text: string): string {
  const element = document.createElement("p");
  element.textContent = text;
  return element.outerHTML.replace(/\n/g, "<br>");
}

/** Copies a link to the message and says briefly whether it worked (T-354). */
export function CopyMessageLink({ onCopy, asText = false }: { onCopy: () => Promise<unknown>; asText?: boolean }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  useEffect(() => {
    if (state === "idle") return;
    const timer = window.setTimeout(() => setState("idle"), 2500);
    return () => window.clearTimeout(timer);
  }, [state]);
  return <>
    {asText ? <button type="button" onClick={() => void onCopy().then(() => setState("copied"), () => setState("failed"))}>{t("chat.copyLink")}</button>
      : <button type="button" className="bc-chat-action" {...named(t("chat.copyLink"))}
        onClick={() => void onCopy().then(() => setState("copied"), () => setState("failed"))}><LinkOutlined aria-hidden="true" /></button>}
    {state !== "idle" && <span role="status" className="bc-chat-action-status">{t(state === "copied" ? "chat.linkCopied" : "chat.linkCopyFailed")}</span>}
  </>;
}
