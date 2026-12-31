import { useAskBeforeLeaving } from "../chat/useAskBeforeLeaving";
import "../chat/NewMessagesLine.css";
import { FileBesideContext, FileBesidePane, type BesideFile } from "../chat/FileBeside";
import { ReactorsCard } from "../chat/ReactorsCard";
import { OPEN_WORKFLOWS, CommandList, exactCommand, matchingCommands, statusCommands, windowCommands, type ComposerCommand } from "../chat/composerCommands";
import { ClipRecorder } from "../chat/ClipRecorder";
import { useClipKinds } from "../chat/clipKinds";
import { StickerPicker } from "../chat/StickerPicker";
import { stickerMessage } from "../../api/stickers";
import { isCustomEmoji, useCustomEmojis } from "../../api/customEmojis";
import { useFileDrop } from "../chat/useFileDrop";
import { RemindMe } from "../chat/RemindMe";
import { ReadingView } from "../chat/ReadingView";
import { RunWorkflow } from "../chat/RunWorkflow";
import { ForwardBar, MAX_FORWARD } from "../chat/ForwardBar";
import { ForwardedCopies, forwardedViews } from "../chat/ForwardedCopies";
import type { ForwardSource, ForwardTarget } from "../chat/forwarding";
import { CopyMessageLink, reactorNames, useQuickReactions } from "../chat/ChatMessageItem";
import { effectiveShortcuts, shortcutKey } from "../chat/messageShortcuts";
import { useSession } from "../../store/session";
import { useAppAllowed } from "../apps/appAccess";
import { EmojiPicker } from "../chat/EmojiPicker";
import { PersonName } from "../../presence/PersonCard";
import { PersonFace } from "../../presence/PersonPhoto";
import { CloseOutlined, CloudOutlined, CodeOutlined, FontSizeOutlined, MessageOutlined, PictureOutlined, PaperClipOutlined, SendOutlined, SmileOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { createContext, Fragment, useContext, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api, ApiError } from "../../api/client";
import { fileObjectUrl } from "../../api/tus";
import { Importance, MessageKind, type ChatMessage, type FileHit } from "../../api/types";
import { CloudFilePicker, type CloudFile } from "../chat/CloudFilePicker";
import { systemText } from "../chat/systemText";
import { SafeHtml } from "../chat/SafeHtml";
import { ChannelMention } from "./ChannelMention";
import { AttachmentList } from "../chat/Attachments";
import { ImageLightbox, LightboxContext, type LightboxImage } from "../chat/Lightbox";
import { useComposeMode } from "../chat/MarkdownEditor";
import { MessageEditor } from "../chat/MessageEditor";
import { RichEditor, type MentionItem, type RichEditorHandle } from "../chat/RichEditor";
import { useShareContact } from "../chat/useShareContact";
import { EmojiGlyph } from "../chat/EmojiGlyph";
import { PollCard } from "../chat/PollCard";
import { AdaptiveCard } from "../chat/AdaptiveCard";
import "./ChannelPosts.css";
import { messageReportsApi } from "../../api/messageReports";
import { ReportMessage } from "../chat/ReportMessage";
import { TrustBadge, type TrustKind } from "../chat/TrustBadge";
import { UploadFailed, useBackgroundSends, type LeftFiles } from "./BackgroundSends";
import { useKeptDraft, type DraftFile, type PostDrafts } from "./useKeptDraft";
import { OlderPosts, PostList, type OlderPostsSource } from "./OlderPosts";
import { ImportantLabel, RepliesLimited, postExtras, usePostOptions, type PostOptions } from "./PostOptions";
import { ScheduledPosts, useSendLater } from "./ScheduledPosts";
import type { PostToSchedule, ScheduledPost } from "../../api/scheduledPosts";

export interface ChannelPostView {
  /** Only its writer and the moderators may reply (T-987); `youMayReply` says whether that includes the person. */
  repliesLimited?: boolean;
  youMayReply?: boolean;
  postId: string;
  subject: string | null;
  post: ChatMessage;
  replyCount: number;
  replies: ChatMessage[];
  /** An announcement's banner colour; its headline is the subject. */
  announcementColor?: string | null;
  /** An announcement's uploaded banner image (T-079), shown instead of the colour. */
  announcementImageId?: string | null;
  following?: boolean;
  meetingId?: string | null;
  meetingLive?: boolean;
  /** Also a reply in that post's thread ("Thread and channel", T-078). */
  repliedInPostId?: string | null;
  /** The team's label or the post's meeting keeps its messages from being forwarded (T-980). */
  forwardingOff?: boolean;
}

/** Announcement banner colours, matching the server's palette. */
export const ANNOUNCEMENT_COLORS = ["blue", "teal", "green", "amber", "red", "violet", "slate"] as const;

interface ChannelPostsProps {
  posts: ChannelPostView[];
  /** Older posts than those shown (BUG-334). */
  older?: OlderPostsSource;
  /** A post or reply opened from a link: the threads layout opens its thread for a reply. */
  linked?: { postId: string; reply: string | null } | null;
  /** Keeps what is written and not sent, for new posts and replies (T-943). */
  drafts?: PostDrafts;
  /** When the person last opened the channel before now (T-471): a "New messages" line goes above the posts since. */
  newSince?: string | null;
  /** Guests and people of other organisations, for the trust badge by their names (T-329). */
  trustOf?: (userId: string) => TrustKind | undefined;
  /** Join the channel meeting a post announces (T-146). */
  onJoinMeeting?: (postId: string) => void;
  /** "Meet now" from a post's replies (T-1030): the room opens in that post. */
  onMeetInPost?: (postId: string) => void;
  loading: boolean;
  /** Display name of a sender. */
  nameOf: (userId: string) => string;
  formatTime: (iso: string) => string;
  canPost: boolean;
  /** Whether the user may reply (moderation can close replies); defaults to `canPost`. */
  canReply?: boolean;
  /** `alsoIn`: other channels to post the same message in (cross-post); empty for one channel. */
  onPost: (subject: string | null, text: string, announcementColor: string | null, alsoIn: string[], attachmentIds: string[], html?: string | null,
    announcementImageId?: string | null, options?: PostOptions) => Promise<void>;
  /** People and groups (@team, @channel, tags) the composers offer after "@" (T-035, T-036, T-061). */
  mentionItems?: MentionItem[];
  /** Uploads a file for a new post; without it posts carry no files. */
  onUpload?: (file: File) => Promise<string>;
  /** "Attach files" from the cloud (T-338): the files I can read in BlueChat, and a copy of one into this channel (its new file id). */
  cloudFiles?: { load: () => Promise<FileHit[]>; copy: (fileId: string) => Promise<string> };
  /** Other channels the user is in, offered for cross-posting (id and "channel · team" label). */
  otherChannels?: { id: string; label: string }[];
  /** `alsoToChannel`: "Thread and channel" in the threads layout (T-078). */
  onReply: (postId: string, text: string, html?: string | null, alsoToChannel?: boolean, attachmentIds?: string[]) => Promise<void>;
  /** My posts and replies waiting to be sent in this channel, and scheduling another (T-986). */
  scheduled?: {
    items: ScheduledPost[];
    onSchedule?: (post: PostToSchedule) => Promise<void>;
    onUpdate?: (id: string, subject: string | null, text: string, html: string | null, sendAt: string) => Promise<void>;
    onSendNow?: (id: string) => Promise<void>;
    onDelete: (id: string) => Promise<void>;
  };
  /** Offers starting a poll as a post (T-041). */
  onCreatePoll?: () => void;
  /** Offers praise as a new post (T-538). */
  onPraise?: () => void;
  /** Follows or stops following a post (its replies land in the feed). */
  onFollow?: (postId: string, following: boolean) => Promise<void>;
  /** Pins or unpins a post in the channel (T-736); absent when I may not pin. */
  onPin?: (postId: string, pinned: boolean) => Promise<void>;
  /** The channel's pinned posts (T-736). */
  pinnedIds?: ReadonlySet<string>;
  /** "Open conversation in new window" on a post (T-752); absent in that window itself. */
  onOpenInWindow?: (postId: string) => void;
  /** Loads every reply of a post; the post's view then lists them all. */
  onShowAllReplies: (postId: string) => void;
  newestFirst: boolean;
  onOrderChange: (newestFirst: boolean) => void;
  /** With these, people edit, delete and restore their own messages and react to any message. */
  currentUserId?: string | null;
  onEdit?: (postId: string, messageId: string, text: string, html?: string | null, importance?: number) => Promise<void>;
  onDelete?: (postId: string, messageId: string, deleted: boolean) => Promise<void>;
  /** A team owner deleting someone else's post or reply (T-630). */
  onOwnerDelete?: (postId: string, messageId: string) => Promise<void>;
  /** Deleting a bot's post or reply, as the messaging policy allows (T-631). */
  onBotDelete?: (postId: string, messageId: string) => Promise<void>;
  onReact?: (postId: string, messageId: string, emoji: string, present: boolean) => Promise<void>;
  /** Saves a message for oneself (T-027); it then shows in the chat list's Saved view. */
  onSave?: (postId: string, messageId: string) => Promise<void>;
  /** Forwards posts and replies to a chat or another channel with a note (T-980). `onStart`: the places are about to be needed. */
  forward?: { targets: ForwardTarget[]; onStart: () => void; onSend: (sources: ForwardSource[], target: string, note: string) => Promise<void> };
  /** "Copy link" on a post (T-354): the address that opens the channel at it. */
  /** A link to a post, or to one of its replies (T-440). */
  postLink?: (postId: string, replyId?: string) => string;
  /** "threads" (T-078): messages flow like a chat, newest at the bottom, and replies open in a side panel. */
  layout?: "posts" | "threads";
  /** The channels one's own post is in, and changing them (T-080: add or remove channels, or cross-post an existing post). */
  postChannels?: {
    thisChannel: { id: string; label: string };
    load: (postId: string) => Promise<string[]>;
    save: (postId: string, channelIds: string[]) => Promise<void>;
  };
}

/** The quick reaction offered under every message; the chat's full picker is reached from chats. */
const QUICK_REACTION = "👍";

/** Choosing messages of the channel to forward (T-980), as in a chat: up to five, then one place and a note. Null: not offered here. */
interface ForwardChoice {
  picked: readonly string[] | null;
  /** Whether this post or reply can go: written text, in a post that may be forwarded. */
  offers: (postId: string, message: ChatMessage) => boolean;
  start: (messageId: string) => void;
  toggle: (messageId: string) => void;
}
const ForwardContext = createContext<ForwardChoice | null>(null);

function Body({ message, currentUserId, nameOf }: { message: ChatMessage; currentUserId?: string | null; nameOf: (id: string) => string }) {
  const { t } = useTranslation();
  if (message.isDeleted) return <p className="bc-post-deleted">{t(message.purged ? "chat.purged" : "posts.deleted")}</p>;
  if (message.poll) return <PollCard poll={message.poll} />;
  // A bot's card sends its actions back to the bot (T-212).
  if (message.card) return <AdaptiveCard card={message.card} onAction={(action) => api.cardAction(message.conversationId, message.id, action)} />;
  return <>
    {message.bodyHtml ? <ChannelMention><SafeHtml className="bc-post-body bc-message-body" html={message.bodyHtml} /></ChannelMention> : message.bodyText && <p className="bc-post-body">{message.bodyText}</p>}
    {message.forwarded && <ForwardedCopies copies={forwardedViews(message.forwarded, currentUserId, t("chat.you"), nameOf)} />}
  </>;
}

/** A notice the server posted (an org-wide team's automatic member changes, T-053): one line and its time, no replies. */
function Notice({ message, nameOf, formatTime }: { message: ChatMessage; nameOf: (id: string) => string; formatTime: (iso: string) => string }) {
  const { t } = useTranslation();
  return <article className="bc-post bc-post-notice"><p>{message.event && systemText(message.event, nameOf, t)} <time dateTime={message.sentAt}>{formatTime(message.sentAt)}</time></p></article>;
}

const isNotice = (message: ChatMessage) => message.kind === MessageKind.System;

function Byline({ message, nameOf, formatTime, trustOf }: { message: ChatMessage; nameOf: (id: string) => string; formatTime: (iso: string) => string;
  trustOf?: (id: string) => TrustKind | undefined }) {
  const trust = message.byApp ? undefined : trustOf?.(message.senderId);
  const { t } = useTranslation();
  // An app's own message (an outgoing webhook's answer, a bot's, T-211) is the app's, though stored under the person who added it;
  // an incoming webhook's stays its owner's, "via" the webhook (D48).
  return <p className="bc-post-byline">{message.byApp && message.via ? <><strong>{message.via}</strong><span className="bc-msg-via">{t("chat.appBadge")}</span></>
    : <><PersonFace userId={message.senderId} name={nameOf(message.senderId)} /><PersonName userId={message.senderId} name={nameOf(message.senderId)} />{trust && <> <TrustBadge kind={trust} /></>}{message.via && <span className="bc-msg-via">{t("chat.via", { app: message.via })}</span>}</>} <time dateTime={message.sentAt}>{formatTime(message.sentAt)}</time>
    {message.editedAt && !message.isDeleted && <span> · {t("chat.edited")}</span>}
    {message.importance === Importance.Important && !message.isDeleted && <ImportantLabel />}</p>;
}

/** A file's bytes as an object URL while shown (the image request needs the session, which an <img> cannot send). */
function useFileUrl(fileId: string | null | undefined): string | null {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    setUrl(null);
    if (!fileId) return;
    let live = true;
    let made: string | null = null;
    void fileObjectUrl(fileId).then((value) => { made = value; if (live) setUrl(value); else URL.revokeObjectURL(value); }).catch(() => undefined);
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [fileId]);
  return url;
}

/** An announcement's banner: its colour, or the uploaded image over it (T-079). */
function Banner({ color, imageId, children }: { color: string; imageId?: string | null; children: React.ReactNode }) {
  const url = useFileUrl(imageId);
  return <h3 className={`bc-post-banner bc-banner-${color}${url ? " bc-post-banner-image" : ""}`}
    style={url ? { "--bc-banner-image": `url("${url}")` } as React.CSSProperties : undefined}>{children}</h3>;
}

type MessageActions = Pick<ChannelPostsProps, "currentUserId" | "onEdit" | "onDelete" | "onOwnerDelete" | "onBotDelete" | "onReact" | "onSave" | "postLink" | "onOpenInWindow" | "nameOf" | "formatTime" | "mentionItems" | "otherChannels" | "postChannels" | "trustOf">;

/** Choosing the channels of one's own post (T-080): this channel and the others the person may post in. */
function PostChannelsEditor({ postId, postChannels, otherChannels, onDone }: {
  postId: string; postChannels: NonNullable<ChannelPostsProps["postChannels"]>; otherChannels: { id: string; label: string }[]; onDone: () => void;
}) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState<Set<string> | null>(null);
  const [failed, setFailed] = useState(false);
  // Loaded once per post: the props object is rebuilt on every render of the page.
  const load = useRef(postChannels.load);
  useEffect(() => {
    let live = true;
    void load.current(postId).then((ids) => { if (live) setChosen(new Set(ids)); }).catch(() => { if (live) setFailed(true); });
    return () => { live = false; };
  }, [postId]);
  const options = [postChannels.thisChannel, ...otherChannels];
  return <form className="bc-post-reply" aria-label={t("posts.channels")} onSubmit={(event) => {
    event.preventDefault();
    if (!chosen) return;
    setFailed(false);
    void postChannels.save(postId, [...chosen]).then(onDone).catch(() => setFailed(true));
  }}>
    {chosen && <fieldset className="bc-team-choice"><legend>{t("posts.postIn")}</legend>
      {options.map((channel) => <label key={channel.id}><input type="checkbox" checked={chosen.has(channel.id)}
        onChange={(event) => setChosen((current) => { const next = new Set(current); if (event.target.checked) next.add(channel.id); else next.delete(channel.id); return next; })} />{channel.label}</label>)}
    </fieldset>}
    <button type="submit" className="bc-people-primary" disabled={!chosen || chosen.size === 0}>{t("posts.saveEdit")}</button>
    <button type="button" onClick={onDone}>{t("posts.cancel")}</button>
    {failed && <p className="bc-composer-error" role="alert">{t("people.failed")}</p>}
  </form>;
}

/** One message of a post (the post itself or a reply): who and when, the body or its editor, reactions and actions. */
function MessageBlock({ postId, message, actions, root = false }: { postId: string; message: ChatMessage; actions: MessageActions;
  /** The post itself, not a reply. */ root?: boolean }) {
  const { t } = useTranslation();
  const { currentUserId, onEdit, onDelete, onOwnerDelete, onBotDelete, onReact, onSave, postLink, onOpenInWindow, nameOf, formatTime, mentionItems, postChannels, otherChannels = [], trustOf } = actions;
  const [editing, setEditing] = useState(false);
  const [saved, setSaved] = useState(false);
  const forwarding = useContext(ForwardContext);
  const forwardable = forwarding?.offers(postId, message) === true;
  const [placing, setPlacing] = useState(false);
  // The reaction choice (T-424), as on a chat message: six quick ones and the whole emoji list; opened from the keyboard, its
  // first emoji takes the focus.
  const [picking, setPicking] = useState(false);
  const [allEmoji, setAllEmoji] = useState(false);
  const pickedByKey = useRef(false);
  const quick = useQuickReactions();
  const picker = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (picking && pickedByKey.current) picker.current?.querySelector<HTMLElement>("button")?.focus();
    if (!picking) { pickedByKey.current = false; setAllEmoji(false); }
  }, [picking]);
  const react = (emoji: string) => {
    setPicking(false);
    const present = message.reactions.find((reaction) => reaction.emoji === emoji)?.userIds.includes(currentUserId ?? "") ?? false;
    if (!present) void onReact?.(postId, message.id, emoji, true);
  };
  const { body, setBody, editor } = useBody();
  const form = useRef<HTMLFormElement>(null);
  // The edit keeps the formatting and mentions: it starts from the stored HTML and sends HTML back.
  const { error, busy, send } = useSend(async (value, html) => { await onEdit?.(postId, message.id, value, html, ...(importance === message.importance ? [] : [importance])); });
  const [importance, setImportance] = useState(message.importance);
  // An app's message is not the person's own to edit or delete (T-211).
  const own = currentUserId != null && message.senderId === currentUserId && !message.byApp;
  const mine = message.reactions.find((reaction) => reaction.emoji === QUICK_REACTION)?.userIds.includes(currentUserId ?? "") ?? false;
  // The keyboard goes back to the post once its editor closes, unless it is elsewhere by then (BUG-176).
  const stopEditing = () => {
    const block = form.current?.closest<HTMLElement>(".bc-post-message");
    if (block?.contains(document.activeElement)) block.focus();
    setEditing(false);
  };
  const startEditing = () => { setBody({ html: message.bodyHtml || plainHtml(message.bodyText), text: message.bodyText }); setImportance(message.importance); setEditing(true); };
  // Single-key shortcuts on a post or reply that has keyboard focus (T-327), as in chat and with the keys the person chose (T-536):
  // reply opens the box of the post's thread and puts the cursor in it; edit and delete (one's own), save; arrows to the previous or
  // next message.
  const keys = effectiveShortcuts(useSession((state) => state.settings?.messageShortcuts));
  const onKey = (event: React.KeyboardEvent<HTMLDivElement>) => {
    if (event.target !== event.currentTarget || event.ctrlKey || event.metaKey || event.altKey || editing) return;
    const key = event.key.startsWith("Arrow") ? event.key : shortcutKey(event.key);
    const is = (action: keyof typeof keys) => key !== null && keys[action] === key;
    const thread = event.currentTarget.closest<HTMLElement>(".bc-thread-panel, .bc-post");
    const run = is("reply") && thread?.querySelector(".bc-post-reply-link[data-action='reply'], form.bc-post-reply") ? () => {
      thread.querySelector<HTMLButtonElement>(".bc-post-reply-link[data-action='reply']")?.click();
      // The box opens on the next render; then the cursor goes into it.
      setTimeout(() => thread.querySelector<HTMLElement>("form.bc-post-reply [contenteditable='true']")?.focus(), 0);
    }
      : is("edit") && own && onEdit && !message.isDeleted ? startEditing
      : is("delete") && own && onDelete && !message.isDeleted ? () => void onDelete(postId, message.id, true)
      : is("save") && onSave && !message.isDeleted && message.kind === 0 ? () => void onSave(postId, message.id).then(() => setSaved(true)).catch(() => undefined)
      : is("forward") && forwardable ? () => forwarding!.start(message.id)
      : key === "ArrowUp" || key === "ArrowDown" ? () => {
        const all = [...document.querySelectorAll<HTMLElement>(".bc-post-message")];
        all[all.indexOf(event.currentTarget) + (key === "ArrowUp" ? -1 : 1)]?.focus();
      } : null;
    if (!run) return;
    event.preventDefault();
    run();
  };
  // A link to this post or reply, also offered from its images (T-492).
  const copyLink = async () => {
    if (!navigator.clipboard || !postLink) throw new Error("copy");
    await navigator.clipboard.writeText(postLink(postId, root ? undefined : message.id));
  };
  return <div className="bc-post-message" tabIndex={0} onKeyDown={onKey} aria-keyshortcuts={[keys.reply, keys.edit, keys.delete, keys.save, forwardable ? keys.forward : ""].filter(Boolean).map((k) => k.length === 1 ? k.toUpperCase() : k).concat("ArrowUp", "ArrowDown").join(" ")} data-root={root || undefined}
    id={`bc-post-msg-${message.id}`}>
    {forwarding?.picked && forwardable && <label className="bc-forward-pick">
      <input type="checkbox" autoFocus={forwarding.picked.length === 1 && forwarding.picked[0] === message.id} checked={forwarding.picked.includes(message.id)} disabled={!forwarding.picked.includes(message.id) && forwarding.picked.length >= MAX_FORWARD}
        onChange={() => forwarding.toggle(message.id)} />{t("chat.forwardPick")}</label>}
    <Byline message={message} nameOf={nameOf} formatTime={formatTime} trustOf={trustOf} />
    {!editing && !message.isDeleted && message.attachments.length > 0 && <div data-message-id={message.id}><AttachmentList attachments={message.attachments} editAltText={own}
      onCopyLink={postLink ? copyLink : undefined} screenQr={!message.byApp && trustOf?.(message.senderId) !== undefined} /></div>}
    {editing ? <form ref={form} className="bc-post-reply" onSubmit={(event) => { event.preventDefault(); void send(body.text.trim(), body.html).then((sent) => { if (sent) stopEditing(); }); }}
      onKeyDown={(event) => { if (event.key === "Escape") stopEditing(); }}>
      <RichEditor ref={editor} autoFocus label={t("posts.editLabel")} initialHtml={message.bodyHtml || plainHtml(message.bodyText)} mentionItems={mentionItems}
        onChange={(html, text) => setBody({ html, text })} onSubmit={() => form.current?.requestSubmit()} />
      {root && <label className="bc-team-toggle"><input type="checkbox" checked={importance === Importance.Important}
        onChange={(event) => setImportance(event.target.checked ? Importance.Important : Importance.Normal)} />{t("posts.markImportant")}</label>}
      <button type="submit" className="bc-people-primary" disabled={busy || !body.text.trim()}>{t("posts.saveEdit")}</button>
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </form> : <Body message={message} currentUserId={currentUserId} nameOf={nameOf} />}
    {!message.isDeleted && message.reactions.length > 0 && <p className="bc-post-reactions">{message.reactions.map((reaction) => {
      const by = reaction.userIds.includes(currentUserId ?? "");
      const people = reaction.userIds.map((id) => id === currentUserId ? t("chat.you") : nameOf(id));
      const who = reactorNames(people, (count) => t("chat.reactionMore", { count }));
      // A reaction is a button that adds or takes back one's own (T-424), when reacting is allowed.
      const label = t("posts.reactionCount", { emoji: reaction.emoji, count: reaction.userIds.length });
      return <ReactorsCard key={reaction.emoji} emoji={reaction.emoji} people={people} ids={reaction.userIds}>{onReact
        ? <button type="button" className="bc-post-reaction" aria-pressed={by} aria-label={who ? t("chat.reactionWho", { label, names: who }) : label}
          onClick={() => void onReact(postId, message.id, reaction.emoji, !by)}><EmojiGlyph value={reaction.emoji} /> {reaction.userIds.length}</button>
        : <span tabIndex={0} aria-label={who ? t("chat.reactionWho", { label, names: who }) : label}><EmojiGlyph value={reaction.emoji} /> {reaction.userIds.length}</span>}</ReactorsCard>;
    })}</p>}
    {/* While choosing what to forward, the buttons make way for the ticks they would cover. */}
    {!editing && !forwarding?.picked && (onReact || onSave || postLink || forwardable || (!message.isDeleted && message.bodyText.trim() !== "") || (own && (onEdit || onDelete || postChannels)) || (!own && (onOwnerDelete || onBotDelete) && !message.isDeleted)) && <div className="bc-post-tools">
      {onReact && !message.isDeleted && <button type="button" aria-pressed={mine} aria-label={t("posts.like")} onClick={() => void onReact(postId, message.id, QUICK_REACTION, !mine)}>{QUICK_REACTION}</button>}
      {onReact && !message.isDeleted && <button type="button" data-action="react" aria-expanded={picking} aria-label={t("chat.addReaction")}
        onClick={(event) => { pickedByKey.current = event.detail === 0; setPicking((open) => !open); }}><SmileOutlined aria-hidden="true" /></button>}
      {onSave && !message.isDeleted && message.kind === 0 && <button type="button" disabled={saved}
        onClick={() => void onSave(postId, message.id).then(() => setSaved(true)).catch(() => undefined)}>{t(saved ? "posts.saved" : "posts.save")}</button>}
      {forwardable && <button type="button" data-action="forward" onClick={() => forwarding!.start(message.id)}>{t("chat.forward")}</button>}
      {!message.isDeleted && message.kind === 0 && message.bodyText.trim() !== "" && <ReadingView author={message.senderId ? nameOf(message.senderId) : ""} text={message.bodyText} />}
      {postLink && !message.isDeleted && <CopyMessageLink asText onCopy={copyLink} />}
      {root && onOpenInWindow && !message.isDeleted && <button type="button" data-action="window" onClick={() => onOpenInWindow(postId)}>{t("posts.openInWindow")}</button>}
      {onSave && !message.isDeleted && message.kind === 0 && <RemindMe onSet={(at) => api.setReminder(message.id, at.toISOString())} label={t("reminders.remindMe")} />}
      {onReact && !message.isDeleted && message.kind === 0 && <RunWorkflow asText conversationId={postId} messageId={message.id} />}
      {/* Someone else's post or reply can be reported as suspicious (T-324). */}
      {onSave && !own && currentUserId != null && !message.isDeleted && message.kind === 0 && !message.byApp
        && <ReportMessage onReport={(reason, note) => messageReportsApi.report(message.conversationId, message.id, reason, note)} />}
      {own && onEdit && !message.isDeleted && <button type="button" onClick={startEditing}>{t("posts.edit")}</button>}
      {own && postChannels && message.sequence === 1 && message.kind === 0 && !message.isDeleted && <button type="button" aria-pressed={placing}
        onClick={() => setPlacing((open) => !open)}>{t("posts.channels")}</button>}
      {!own && onOwnerDelete && !message.isDeleted && !message.purged && message.kind === 0 && !message.byApp && <button type="button"
        onClick={() => void onOwnerDelete(postId, message.id)}>{t("posts.delete")}</button>}
      {!own && onBotDelete && message.byApp && !message.isDeleted && !message.purged && <button type="button"
        onClick={() => void onBotDelete(postId, message.id)}>{t("posts.delete")}</button>}
      {own && onDelete && !message.purged && <button type="button" onClick={() => void onDelete(postId, message.id, !message.isDeleted)}>{t(message.isDeleted ? "posts.restore" : "posts.delete")}</button>}
    </div>}
    {picking && onReact && <div ref={picker} className="bc-post-reaction-picker" role="group" aria-label={t("chat.addReaction")}
      onKeyDown={(event) => { if (event.key === "Escape") { event.preventDefault(); setPicking(false); } }}>
      {quick.map((emoji) => <button key={emoji} type="button" aria-label={t("chat.reactWith", { emoji })} onClick={() => react(emoji)}><EmojiGlyph value={emoji} /></button>)}
      <button type="button" aria-expanded={allEmoji} onClick={() => setAllEmoji((open) => !open)}>{t("chat.moreReactions")}</button>
      <button type="button" onClick={() => { setPicking(false); window.dispatchEvent(new Event("bc:customize-reactions")); }}>{t("chat.customizeReactions")}</button>
    </div>}
    {picking && onReact && allEmoji && <EmojiPicker custom label={t("chat.addReaction")} onClose={() => setAllEmoji(false)} onPick={react} />}
    {placing && postChannels && <PostChannelsEditor postId={postId} postChannels={postChannels} otherChannels={otherChannels} onDone={() => setPlacing(false)} />}
  </div>;
}

function useSend(action: (text: string, html: string | null) => Promise<void>) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const send = async (text: string, html: string | null = null) => {
    setError(null);
    setBusy(true);
    try { await action(text, html); return true; } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); return false; } finally { setBusy(false); }
  };
  return { error, busy, send };
}

/**
 * Sends from a reply or thread box (BUG-173): the text leaves the box at once, so what is typed meanwhile is the next message; messages go one
 * after the other, and one that could not be sent comes back into the box. One whose files are still uploading goes in the background (T-1035).
 */
function useSendQueue(editor: React.RefObject<RichEditorHandle | null>, attachments: ReturnType<typeof useAttachments>,
  /** `sendAt`: scheduled for that time instead of sent now (T-986). */
  action: (text: string, html: string | null, fileIds: string[], sendAt: string | null) => Promise<void>, kept?: Pick<ReturnType<typeof useKeptDraft>, "leaving" | "sent" | "failed">) {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [onTheWay, setOnTheWay] = useState(0);
  const queue = useRef<Promise<void>>(Promise.resolve());
  const background = useBackgroundSends(kept);
  useAskBeforeLeaving(onTheWay > 0);
  const withFiles = attachments.files.length > 0 || attachments.pending.length > 0;
  const send = (text: string, html: string | null, sendAt: string | null = null) => {
    if (busy || (!text && !withFiles)) return;
    setError(null);
    if (attachments.pending.length > 0) {
      // Its files are still uploading: it goes when they are in, and whatever is written meanwhile goes before it (T-1035).
      editor.current?.take();
      background.start({ subject: "", text, html: html ?? "" }, attachments.leave(), (fileIds) => action(text, html, fileIds, sendAt));
      return;
    }

    if (withFiles) setBusy(true);
    setOnTheWay((count) => count + 1);
    kept?.leaving();
    const putBack = editor.current?.take();
    queue.current = queue.current.then(async () => {
      const fileIds = withFiles ? await attachments.ready() : [];
      await action(text, html, fileIds, sendAt);
      if (withFiles) attachments.sent(fileIds);
      kept?.sent();
    }).catch((failure: unknown) => {
      setError(failure instanceof ApiError ? failure.title : t("people.failed"));
      putBack?.();
      kept?.failed({ text, html });
    }).finally(() => { if (withFiles) setBusy(false); setOnTheWay((count) => count - 1); });
  };
  return { error, busy, send, withFiles, sending: background.list };
}

interface Uploads { done: DraftFile[]; going: Set<Promise<void>>; names: string[]; failed: { name: string; again: () => void }[] }

/**
 * Files attached to a post or thread start uploading as soon as they are chosen, and the person keeps writing and may send at once: the message
 * leaves with its uploads and goes once they are in (T-315, T-1035). An upload that fails while it is in the box is dropped with a message.
 */
function useAttachments(onUpload?: (file: File) => Promise<string>, copy?: (fileId: string) => Promise<string>) {
  const { t } = useTranslation();
  // The ref is the truth a send reads; the state renders it. A message that leaves takes these uploads along and the box starts new ones.
  const box = useRef<Uploads>({ done: [], going: new Set(), names: [], failed: [] });
  const [files, setFiles] = useState<DraftFile[]>([]);
  const [pending, setPending] = useState<string[]>([]);
  const [failed, setFailed] = useState<string | null>(null);
  const keep = (next: DraftFile[]) => { box.current.done = next; setFiles(next); };
  // Told of each file that is in, also when the box is gone by then: the draft keeps it (T-966).
  const added = useRef<((file: DraftFile) => void) | undefined>(undefined);
  const upload = (own: Uploads, name: string, work: () => Promise<string>) => {
    own.names = [...own.names, name];
    if (own === box.current) setPending(own.names);
    const job: Promise<void> = work().then((id) => {
      own.done = [...own.done, { id, name }];
      if (own === box.current) { setFiles(own.done); added.current?.({ id, name }); }
    }).catch(() => {
      if (own === box.current) setFailed(t("posts.uploadFailed", { name }));
      else own.failed.push({ name, again: () => upload(own, name, work) });
    }).finally(() => {
      own.going.delete(job);
      const index = own.names.indexOf(name);
      own.names = own.names.filter((_, i) => i !== index);
      if (own === box.current) setPending(own.names);
    });
    own.going.add(job);
  };
  const attach = (chosen: FileList | File[] | null) => {
    if (!chosen || !onUpload) return;
    setFailed(null);
    for (const file of Array.from(chosen)) upload(box.current, file.name, () => onUpload(file));
  };
  // Files already in BlueChat (T-338) are copied into the channel the same way: the send waits for the copies too.
  const attachCopies = (chosen: CloudFile[]) => {
    if (!copy) return;
    setFailed(null);
    for (const file of chosen) upload(box.current, file.name, () => copy(file.fileId));
  };
  const restore = (kept: DraftFile[] | undefined) => { if (kept?.length) keep([...box.current.done, ...kept.filter((file) => !box.current.done.some((x) => x.id === file.id))]); };
  /** The message leaves with its files, those still uploading too; the box is empty. */
  const leave = (): LeftFiles => {
    const own = box.current;
    box.current = { done: [], going: new Set(), names: [], failed: [] };
    setFiles([]);
    setPending([]);
    setFailed(null);
    return { names: [...own.done.map((file) => file.name), ...own.names], done: () => own.done, ready: async () => {
      own.failed.splice(0).forEach((file) => file.again());
      await Promise.all([...own.going]);
      if (own.failed.length > 0) throw new UploadFailed(t("posts.uploadFailed", { name: own.failed.map((file) => file.name).join(", ") }));
      return own.done.map((file) => file.id);
    } };
  };
  const ready = async () => { await Promise.all([...box.current.going]); return box.current.done.map((file) => file.id); };
  return { files, pending, failed, attach, attachCopies, ready, leave, restore, added, clear: () => { keep([]); setFailed(null); },
    sent: (ids: string[]) => { keep(box.current.done.filter((file) => !ids.includes(file.id))); setFailed(null); },
    remove: (id: string) => keep(box.current.done.filter((file) => file.id !== id)) };
}

/** A sticker for a channel compose box (T-449), as in a chat's: picked from the library, it goes at once as its own message. */
function useStickerButton(post: (text: string, html: string) => Promise<void>) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const { error, busy, send } = useSend((text, html) => post(text, html ?? ""));
  const button = <button type="button" className="bc-chat-action bc-post-format" aria-label={t("sticker.title")} aria-expanded={open}
    disabled={busy} onClick={() => setOpen((value) => !value)}><PictureOutlined aria-hidden="true" /></button>;
  const picker = open ? <StickerPicker disabled={busy} onClose={() => setOpen(false)}
    onPick={(sticker) => { const { text, html } = stickerMessage(sticker); void send(text, html).then((sent) => { if (sent) setOpen(false); }); }} /> : null;
  return { button, picker, error };
}

/**
 * A video or audio clip for a channel compose box (T-463), as in a chat's (T-462): the recorder opens from its button or Alt+Shift+E,
 * and the clip is attached like any file (it starts uploading at once).
 */
function useClipButton(editor: React.RefObject<RichEditorHandle | null>, attach: ((files: File[]) => void) | undefined) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  // Clips my messaging policy allows in channels (T-633).
  const kinds = useClipKinds("channel");
  if (!kinds.video && !kinds.audio) attach = undefined;
  const button = attach ? <button type="button" className="bc-chat-action bc-post-format" aria-label={t("clip.title")} title="Alt+Shift+E"
    aria-expanded={open} onClick={() => setOpen((value) => !value)}><VideoCameraOutlined aria-hidden="true" /></button> : null;
  const recorder = open && attach
    ? <ClipRecorder video={kinds.video} audio={kinds.audio} onDone={(file) => attach([file])} onClose={() => { setOpen(false); editor.current?.focus(); }} /> : null;
  const onKeyDown = (event: React.KeyboardEvent<HTMLFormElement>) => {
    if (!attach || event.code !== "KeyE" || !event.altKey || !event.shiftKey || event.ctrlKey || event.metaKey) return;
    event.preventDefault();
    setOpen(true);
  };
  return { button, recorder, onKeyDown, open: attach ? () => setOpen(true) : undefined };
}

/**
 * The "New messages" line in a channel (T-471, as in a chat, T-441): posts by others since the person last opened the channel.
 * Oldest first, it goes above the first of them (not above the very first post shown); newest first, below the oldest of them.
 */
function useNewLine(ordered: ChannelPostView[], since: string | null | undefined, me: string | undefined, newestFirst: boolean) {
  const { t } = useTranslation();
  const sinceMs = since ? Date.parse(since) : NaN;
  const isNew = (item: ChannelPostView) => !Number.isNaN(sinceMs) && !isNotice(item.post) && item.post.senderId !== me && Date.parse(item.post.sentAt) > sinceMs;
  let before: string | undefined;
  if (newestFirst) {
    const oldestNew = ordered.reduce((found, item, index) => isNew(item) ? index : found, -1);
    before = oldestNew >= 0 ? ordered[oldestNew + 1]?.postId : undefined;
  } else {
    const firstNew = ordered.findIndex(isNew);
    before = firstNew > 0 ? ordered[firstNew]!.postId : undefined;
  }
  const element = <div className="bc-chat-new-line" role="separator" aria-label={t("chat.newMessages")}><span>{t("chat.newMessages")}</span></div>;
  // Replies by others since the visit in a post that is not new itself (T-473): the post says how many.
  const newReplies = (item: ChannelPostView) => isNew(item) || Number.isNaN(sinceMs) ? 0
    : item.replies.filter((reply) => !reply.isDeleted && reply.senderId !== me && Date.parse(reply.sentAt) > sinceMs).length;
  const newRepliesNote = (item: ChannelPostView) => {
    const count = newReplies(item);
    return count > 0 ? <p className="bc-post-new-replies">{t("posts.newReplies", { count })}</p> : null;
  };
  return { before, element, newRepliesNote };
}

/**
 * The "/" commands in a channel compose box (T-467; Microsoft Support "Use commands in Teams", read again 2026-12-14: commands work in
 * "any chat, channel, meeting conversation, or the search bar"): the status ones, /code, /record, /shortcuts and /goto, as in a chat's.
 */
function useChannelCommands(text: string, reset: () => void, editor: React.RefObject<RichEditorHandle | null>, openClip: (() => void) | undefined,
  sendLater: (() => void) | undefined) {
  const { t } = useTranslation();
  const guest = useSession((s) => s.me?.isGuest === true);
  const workflowsAllowed = useAppAllowed("workflows") && !guest;
  const all: ComposerCommand[] = [
    ...statusCommands(t),
    { name: "code", label: t("composer.command.code"), run: () => editor.current?.codeBlock() },
    ...(openClip ? [{ name: "record", label: t("composer.command.record"), run: openClip }] : []),
    ...(sendLater ? [{ name: "schedulemessage", label: t("composer.command.schedulemessage"), run: sendLater }] : []),
    ...(workflowsAllowed ? [{ name: "workflows", label: t("composer.command.workflows"), run: () => window.dispatchEvent(new Event(OPEN_WORKFLOWS)) }] : []),
    ...windowCommands(t),
  ];
  const run = (command: ComposerCommand) => { reset(); command.run(); };
  const list = <CommandList commands={matchingCommands(text, all)} onRun={run} />;
  const takeExact = () => {
    const command = exactCommand(text, all);
    if (!command) return false;
    run(command);
    return true;
  };
  return { list, takeExact };
}

/** An emoji for a channel compose box (T-447), as in a chat's: the whole list, the pick goes in where the text cursor is. */
function useEmojiButton(editor: React.RefObject<RichEditorHandle | null>) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  // The organisation's own emojis too (T-448), as in a chat's box: loaded once the list is opened.
  const library = useCustomEmojis(open);
  const put = (emoji: string) => {
    const custom = isCustomEmoji(emoji) ? library?.emojis.find((item) => item.key === emoji) : undefined;
    if (custom) editor.current?.insertCustomEmoji(custom.key, custom.name);
    else if (!isCustomEmoji(emoji)) editor.current?.insertText(emoji);
  };
  const button = <button type="button" className="bc-chat-action bc-post-format" aria-label={t("composer.chooseEmoji")} aria-expanded={open}
    onClick={() => setOpen((value) => !value)}><SmileOutlined aria-hidden="true" /></button>;
  const picker = open ? <EmojiPicker label={t("composer.chooseEmoji")} custom onClose={() => { setOpen(false); editor.current?.focus(); }}
    onPick={(emoji) => { put(emoji); setOpen(false); editor.current?.focus(); }} /> : null;
  return { button, picker };
}

/**
 * The formatting toolbar of a channel compose box (T-446), as in a chat's (T-420, T-435): a button shows or hides it, Ctrl+Shift+X
 * toggles it, Alt+F10 opens it and goes to it (the editor itself moves there when it is already shown).
 */
function useFormatBar() {
  const { t } = useTranslation();
  const [on, setOn] = useState(false);
  const [mode] = useComposeMode();
  const button = mode === "markdown" ? null : <button type="button" className="bc-chat-action bc-post-format" aria-label={t("composer.format.toggle")} aria-pressed={on}
    title="Ctrl+Shift+X" onClick={() => setOn((value) => !value)}><FontSizeOutlined aria-hidden="true" /></button>;
  const onKeyDown = (event: React.KeyboardEvent<HTMLFormElement>) => {
    const mod = event.ctrlKey || event.metaKey;
    if (mod && event.shiftKey && !event.altKey && event.code === "KeyX") {
      event.preventDefault();
      setOn((value) => !value);
    } else if (event.key === "F10" && event.altKey && !mod && !event.shiftKey && !on) {
      event.preventDefault();
      setOn(true);
      const form = event.currentTarget;
      window.setTimeout(() => form.querySelector<HTMLElement>(".bc-rich-toolbar button")?.focus(), 0);
    }
  };
  return { on, button, onKeyDown };
}

/**
 * A linked reply (T-440) brought into view and focused once it is on screen: the post's replies may still be rendering, so it looks
 * again every 100 ms for two seconds. Returns a function that stops looking.
 */
export function revealPostMessage(messageId: string, tries = 20): () => void {
  let timer = 0;
  const look = (left: number) => {
    const found = document.getElementById(`bc-post-msg-${messageId}`);
    if (found) { found.scrollIntoView?.({ block: "center" }); found.focus({ preventScroll: true }); }
    else if (left > 1) timer = window.setTimeout(() => look(left - 1), 100);
  };
  look(tries);
  return () => window.clearTimeout(timer);
}

/** The "Attach files" from the cloud button and its picker (T-338). */
function CloudAttach({ cloud, attachments }: { cloud: NonNullable<ChannelPostsProps["cloudFiles"]>; attachments: ReturnType<typeof useAttachments> }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return <>
    <button type="button" className="bc-chat-action bc-post-attach" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
      <CloudOutlined aria-hidden="true" />{t("composer.cloudFiles")}</button>
    {open && <CloudFilePicker load={cloud.load} max={Math.max(0, MAX_POST_FILES - attachments.files.length - attachments.pending.length)}
      onClose={() => setOpen(false)} onPick={(picked) => { attachments.attachCopies(picked); setOpen(false); }} />}
  </>;
}

/** As many files as a chat message carries (T-335). */
const MAX_POST_FILES = 10;

/** Writing in Markdown or formatted (T-1048): the same choice as in chats, for every box. */
function useMarkdownButton() {
  const { t } = useTranslation();
  const [mode, setMode] = useComposeMode();
  const label = t(mode === "markdown" ? "composer.markdown.toRich" : "composer.markdown.toMarkdown");
  return <button type="button" className="bc-chat-action bc-post-format" aria-label={label} title={label} aria-pressed={mode === "markdown"}
    onClick={() => setMode(mode === "markdown" ? "rich" : "markdown")}><CodeOutlined aria-hidden="true" /></button>;
}

/** The attached files, with a remove button each, and the ones still uploading. */
function AttachmentChips({ attachments }: { attachments: ReturnType<typeof useAttachments> }) {
  const { t } = useTranslation();
  if (attachments.files.length === 0 && attachments.pending.length === 0) return null;
  return <ul className="bc-people-chips" aria-label={t("posts.files")}>
    {attachments.files.map((file) => <li key={file.id}>{file.name}
      <button type="button" aria-label={t("posts.removeFile", { name: file.name })} onClick={() => attachments.remove(file.id)}><CloseOutlined aria-hidden="true" /></button></li>)}
    {attachments.pending.map((name, index) => <li key={`pending-${index}`} role="status">{t("posts.uploadingFile", { name })}</li>)}
  </ul>;
}

/** The uploaded files as a draft keeps them (T-966). */
const filesOf = (attachments: ReturnType<typeof useAttachments>) => attachments.files.length > 0 ? { files: attachments.files } : {};

/** Plain text as editor HTML (paragraphs, escaped). */
function plainHtml(text: string): string {
  const escape = (line: string) => line.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  return text.split("\n").map((line) => `<p>${escape(line)}</p>`).join("");
}

/** A composer's body: the editor's HTML (formatting and mentions) and its plain text. */
/** People in the organisation, for sharing a contact (T-750); the client is read only when searching. */
const findPeople = (query: string) => api.people(query);

function useBody() {
  const [body, setBody] = useState({ html: "", text: "" });
  const editor = useRef<RichEditorHandle>(null);
  const reset = () => { setBody({ html: "", text: "" }); setStart((current) => ({ ...current, html: "" })); editor.current?.clear(); };
  // What the editor opens with; a new `key` draws it again with that.
  const [start, setStart] = useState({ html: "", key: 0 });
  const open = (html: string, text: string) => { setBody({ html, text }); setStart((current) => ({ html, key: current.key + 1 })); };
  return { body, setBody, editor, reset, start, open };
}

function ReplyBox({ postId, drafts, onReply, startOpen = false, mentionItems, offerChannel = false, onUpload, cloudFiles, onSchedule, onMeetNow }: { postId: string; drafts?: PostDrafts;
  /** Not while the post has a meeting on, which is joined from the post. */
  onMeetNow?: () => void;
  onReply: (postId: string, text: string, html?: string | null, alsoToChannel?: boolean, attachmentIds?: string[]) => Promise<void>;
  startOpen?: boolean; mentionItems?: MentionItem[]; offerChannel?: boolean;
  /** Files with a reply (T-442), from this device or from BlueChat, as with a post. */
  onUpload?: ChannelPostsProps["onUpload"]; cloudFiles?: ChannelPostsProps["cloudFiles"];
  onSchedule?: (post: PostToSchedule) => Promise<void> }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(startOpen);
  // Opened by the person, not by a kept draft: the cursor goes into the box.
  const [asked, setAsked] = useState(false);
  const later = useSendLater(onSchedule !== undefined);
  const [alsoToChannel, setAlsoToChannel] = useState(false);
  const { body, setBody, editor, reset, start, open: openWith } = useBody();
  const attachments = useAttachments(onUpload, cloudFiles?.copy);
  const kept = useKeptDraft(drafts, postId, { subject: "", ...body, ...filesOf(attachments) },
    (draft) => { openWith(draft.html, draft.text); attachments.restore(draft.files); setOpen(true); });
  attachments.added.current = kept.added;
  const shareContact = useShareContact(editor, findPeople);
  const form = useRef<HTMLFormElement>(null);
  const fileDrop = useFileDrop<HTMLFormElement>(onUpload ? attachments.attach : undefined);
  const format = useFormatBar();
  const markdown = useMarkdownButton();
  const emoji = useEmojiButton(editor);
  const { error, busy, send, withFiles, sending } = useSendQueue(editor, attachments, async (value, html, fileIds, sendAt) => {
    if (sendAt) return later.keep(onSchedule!({ postId, subject: null, text: value, html, sendAt, attachmentIds: fileIds, alsoToChannel }));
    if (fileIds.length > 0) return onReply(postId, value, html, alsoToChannel, fileIds);
    return alsoToChannel ? onReply(postId, value, html, true) : onReply(postId, value, html);
  }, kept);
  const sticker = useStickerButton((text, html) => onReply(postId, text, html));
  const clip = useClipButton(editor, onUpload ? attachments.attach : undefined);
  const commands = useChannelCommands(body.text, reset, editor, clip.open, later.open);
  if (!open) return <button type="button" className="bc-post-reply-link" data-action="reply" onClick={() => { setAsked(true); setOpen(true); }}>{t("posts.reply")}</button>;
  return <form ref={form} className={`bc-post-reply${fileDrop.over ? " bc-file-over" : ""}`} {...fileDrop.props} onKeyDown={(event) => { format.onKeyDown(event); clip.onKeyDown(event); }}
    onSubmit={(event) => { event.preventDefault(); if (commands.takeExact()) return;
      const sendAt = later.take();
      if (sendAt === false || (sendAt && !body.text.trim() && !withFiles)) return;
      send(body.text.trim(), body.html, sendAt); later.close(); }}>
    {offerChannel && <label className="bc-post-reply-where">{t("posts.replyWhere")}
      <select value={alsoToChannel ? "both" : "thread"} onChange={(event) => setAlsoToChannel(event.target.value === "both")}>
        <option value="thread">{t("posts.threadOnly")}</option>
        <option value="both">{t("posts.threadAndChannel")}</option>
      </select></label>}
    {sending}
    {commands.list}
    <MessageEditor key={start.key} html={body.html} autoFocus={asked} initialHtml={start.html} ref={editor} label={t("posts.replyLabel")} placeholder={t("posts.replyLabel")} mentionItems={mentionItems} enterSends
      onFiles={onUpload ? attachments.attach : undefined} showToolbar={format.on}
      onChange={(html, text) => setBody({ html, text })} onSubmit={() => form.current?.requestSubmit()} {...shareContact.editorProps} />
    {shareContact.dialog}
    <AttachmentChips attachments={attachments} />
    <div className="bc-post-new-actions">
      {format.button}{markdown}{emoji.button}{sticker.button}{clip.button}{later.button}
      {onUpload && <label className="bc-chat-action bc-post-attach"><PaperClipOutlined aria-hidden="true" />{t("posts.attach")}
        <input type="file" multiple className="bc-teams-sr" onChange={(event) => {
          const chosen = Array.from(event.target.files ?? []);
          event.target.value = "";
          attachments.attach(chosen);
        }} /></label>}
      {cloudFiles && <CloudAttach cloud={cloudFiles} attachments={attachments} />}
      {onMeetNow && <button type="button" className="bc-chat-action bc-post-attach" onClick={onMeetNow}><VideoCameraOutlined aria-hidden="true" />{t("posts.meetNow")}</button>}
    </div>
    {emoji.picker}{sticker.picker}{clip.recorder}{later.field}
    <button type="submit" className="bc-people-primary" disabled={busy || (!body.text.trim() && !withFiles)} aria-label={t(later.active ? "posts.scheduleReply" : "posts.sendReply")}><SendOutlined aria-hidden="true" /></button>
    {(later.error || error || sticker.error || attachments.failed) && <p className="bc-composer-error" role="alert">{later.error ?? error ?? sticker.error ?? attachments.failed}</p>}
  </form>;
}

/** A channel in the posts layout: start a post with an optional subject, read posts with their newest replies, reply. */
export function ChannelPosts(props: ChannelPostsProps) {
  // The image viewer walks the images of the posts and replies shown, oldest first (T-317 in channels).
  const [viewing, setViewing] = useState<string | null>(null);
  const images: LightboxImage[] = [...props.posts].sort((a, b) => a.post.sentAt.localeCompare(b.post.sentAt))
    .flatMap((item) => [item.post, ...item.replies]).flatMap((message) => message.isDeleted ? [] : message.attachments
      .filter((file) => file.inline && file.contentType.startsWith("image/"))
      .map((file) => ({ fileId: file.fileId, name: file.name, messageId: message.id, author: props.nameOf(message.senderId),
        screenQr: !message.byApp && props.trustOf?.(message.senderId) !== undefined })));
  // A PDF, HTML or Markdown file from a post opens beside the channel's conversation (T-824; MC1562279: "from a chat or channel message").
  const [beside, setBeside] = useState<BesideFile | null>(null);
  const [picked, setPicked] = useState<string[] | null>(null);
  const { forward } = props;
  const offers = (postId: string, message: ChatMessage) => !message.isDeleted && message.kind === 0 && (message.bodyText.trim() !== "" || message.attachments.length > 0)
    && props.posts.some((item) => item.postId === postId && !item.forwardingOff);
  // Only what is still there and may still go: a message deleted, or a label put on, while choosing takes it out of the choice.
  const chosen = picked ? props.posts.flatMap((item) => [item.post, ...item.replies].filter((message) => picked.includes(message.id) && offers(item.postId, message))
    .map((message) => ({ conversationId: item.postId, messageId: message.id, fileIds: message.attachments.map((file) => file.fileId) }))) : [];
  // The keyboard goes back to the message the choice began with.
  const stopForwarding = () => {
    const first = picked?.[0];
    setPicked(null);
    if (first) document.getElementById(`bc-post-msg-${first}`)?.focus();
  };
  const choice: ForwardChoice | null = forward ? {
    picked: picked && chosen.map((item) => item.messageId), offers,
    start: (id) => { forward.onStart(); setPicked((current) => current && current.length < MAX_FORWARD ? [...new Set([...current, id])] : current ?? [id]); },
    toggle: (id) => setPicked((current) => current && (current.includes(id) ? current.filter((other) => other !== id) : [...current, id])),
  } : null;
  const view = props.layout === "threads" ? <ChannelThreads {...props} /> : <ChannelPostList {...props} />;
  return <LightboxContext.Provider value={setViewing}><ForwardContext.Provider value={choice}>
    <FileBesideContext.Provider value={setBeside}>
      {beside ? <div className="bc-posts-beside">
        <div className="bc-posts-beside-main">{view}</div>
        <FileBesidePane key={beside.fileId} file={beside} onClose={() => setBeside(null)} />
      </div> : view}
    </FileBesideContext.Provider>
    {forward && picked && <ForwardBar count={chosen.length} targets={forward.targets} files={chosen.reduce((sum, item) => sum + item.fileIds.length, 0)} onCancel={stopForwarding}
      onSend={async (target, note) => {
        await forward.onSend(chosen, target, note);
        stopForwarding();
      }} />}
    {viewing && images.some((image) => image.fileId === viewing) && <ImageLightbox images={images} startId={viewing} onClose={() => setViewing(null)}
      onShowMessage={(id) => document.querySelector(`[data-message-id="${CSS.escape(id)}"]`)?.scrollIntoView?.({ block: "center" })} />}
  </ForwardContext.Provider></LightboxContext.Provider>;
}

/** A post's subject, or an announcement's headline on its banner. */
function PostHeading({ item }: { item: ChannelPostView }) {
  const { t } = useTranslation();
  if (item.announcementColor) return <Banner color={item.announcementColor} imageId={item.announcementImageId}><small>{t("posts.announcement")}</small>{item.subject}</Banner>;
  return item.subject ? <h3>{item.subject}</h3> : null;
}

/** The threads layout (T-078). Microsoft: "begin a new conversation by typing a message, then select Send"; "Reply in thread"
 * opens "the threaded conversation in a side panel"
 * (support.microsoft.com/en-us/teams/teams-channels/send-or-reply-to-a-channel-message-in-microsoft-teams, read 2026-11-29). */
/** Whether the person may reply in a post: the channel lets them, and so did its writer (T-987). */
const mayReply = (item: ChannelPostView, canReply: boolean) => canReply && item.youMayReply !== false;

function ChannelThreads({ posts, drafts, loading, nameOf, formatTime, trustOf, canPost, canReply = canPost, onUpload, cloudFiles, onPost, onReply, onShowAllReplies, currentUserId,
  onEdit, onDelete, onOwnerDelete, onBotDelete, onReact, onSave, postLink, onOpenInWindow, mentionItems, onFollow, onPin, pinnedIds, otherChannels, postChannels, onCreatePoll, onPraise, onJoinMeeting, onMeetInPost, newSince, scheduled, older, linked }: ChannelPostsProps) {
  const { t } = useTranslation();
  const actions: MessageActions = { currentUserId, onEdit, onDelete, onOwnerDelete, onBotDelete, onReact, onSave, postLink, onOpenInWindow, nameOf, formatTime, mentionItems, otherChannels, postChannels, trustOf };
  const { body, setBody, editor, reset, start, open: openWith } = useBody();
  const attachments = useAttachments(onUpload, cloudFiles?.copy);
  const choices = usePostOptions();
  const kept = useKeptDraft(drafts, null, { subject: "", ...body, ...filesOf(attachments), ...choices.options }, (draft) => { openWith(draft.html, draft.text); attachments.restore(draft.files); choices.restore(draft); });
  attachments.added.current = kept.added;
  const shareContact = useShareContact(editor, findPeople);
  const form = useRef<HTMLFormElement>(null);
  const [open, setOpen] = useState<string | null>(null);
  useEffect(() => { if (linked?.reply) setOpen(linked.postId); }, [linked]);
  const fileDrop = useFileDrop<HTMLFormElement>(onUpload ? attachments.attach : undefined);
  const format = useFormatBar();
  const markdown = useMarkdownButton();
  const emoji = useEmojiButton(editor);
  // The choices of the message that leaves the box, as they are then; the next one starts without them.
  const { error, busy, send, sending } = useSendQueue(editor, attachments, async (value, html, fileIds, sendAt) => sendAt
    ? later.keep(scheduled!.onSchedule!({ postId: null, subject: null, text: value, html, sendAt, attachmentIds: fileIds, ...choices.options })) : onPost(null, value, null, [], fileIds, html, ...postExtras(null, choices.options)), kept);
  const later = useSendLater(scheduled?.onSchedule !== undefined);
  const sticker = useStickerButton((text, html) => onPost(null, text, null, [], [], html));
  const clip = useClipButton(editor, onUpload ? attachments.attach : undefined);
  const commands = useChannelCommands(body.text, reset, editor, clip.open, later.open);
  const thread = posts.find((item) => item.postId === open);
  const ordered = [...posts].reverse();
  const newLine = useNewLine(ordered, newSince, currentUserId ?? undefined, false);
  // Meetings on now in this channel (T-343), above the conversation: open their thread or join.
  const live = posts.filter((item) => item.meetingId && item.meetingLive);
  return <div className="bc-threads">
    <div className="bc-threads-main">
      {live.length > 0 && <ul className="bc-threads-live" aria-label={t("posts.liveMeetings")}>{live.map((item) => <li key={item.postId}>
        <span className="bc-threads-live-dot" aria-hidden="true" /><span>{t("posts.meetingOn")}</span>
        <button type="button" className="bc-post-reply-link" data-action="reply" onClick={() => { setOpen(item.postId); onShowAllReplies(item.postId); }}>{t("posts.openThread")}</button>
        {onJoinMeeting && <button type="button" className="bc-people-primary" onClick={() => onJoinMeeting(item.postId)}>{t("meeting.join")}</button>}
      </li>)}</ul>}
      {loading ? <p className="bc-teams-status">{t("app.loading")}</p> : posts.length === 0 ? <div className="bc-teams-empty"><h3>{t("posts.emptyTitle")}</h3><p>{t("posts.emptyThreads")}</p></div>
        : <PostList newestFirst={false} since={newSince ?? null} className="bc-post-list">{older?.more && older.gap === null && <OlderPosts key="older" older={older} loaded={posts.length} />}{ordered.map((item) => <Fragment key={item.postId}><li>{item.postId === newLine.before && newLine.element}{isNotice(item.post) ? <Notice message={item.post} nameOf={nameOf} formatTime={formatTime} /> : <>
          <article className={`bc-post bc-thread-root${open === item.postId ? " is-open" : ""}`} aria-label={t("posts.untitled", { name: nameOf(item.post.senderId) })}>
            {item.repliedInPostId && posts.some((other) => other.postId === item.repliedInPostId) && <button type="button" className="bc-post-replied-in"
              onClick={() => { setOpen(item.repliedInPostId!); onShowAllReplies(item.repliedInPostId!); }}>{t("posts.repliedInThread")}</button>}
            {item.meetingId && <p className="bc-post-meeting"><span>{t(item.meetingLive ? "posts.meetingOn" : "posts.meetingOver")}</span>
              {item.meetingLive && onJoinMeeting && <button type="button" className="bc-people-primary" onClick={() => onJoinMeeting(item.postId)}>{t("meeting.join")}</button>}</p>}
            <PostHeading item={item} />
            <MessageBlock postId={item.postId} message={item.post} actions={actions} root />
            {newLine.newRepliesNote(item)}
            <button type="button" className="bc-post-reply-link" aria-expanded={open === item.postId}
              onClick={() => { setOpen(item.postId); onShowAllReplies(item.postId); }}>
              {item.replyCount > 0 ? t("posts.threadReplies", { count: item.replyCount }) : t(mayReply(item, canReply) ? "posts.replyInThread" : "posts.openThread")}</button>
          </article></>}
        </li>{older?.more && older.gap === item.postId && <OlderPosts older={older} loaded={posts.length} />}</Fragment>)}</PostList>}
      {scheduled && <ScheduledPosts {...scheduled} formatTime={formatTime} mentionItems={mentionItems} />}
      {canPost && <form ref={form} className={`bc-thread-compose${fileDrop.over ? " bc-file-over" : ""}`} aria-label={t("posts.new")} {...fileDrop.props} onKeyDown={(event) => { format.onKeyDown(event); clip.onKeyDown(event); choices.onKeyDown(event); }} onSubmit={(event) => {
        event.preventDefault();
        if (commands.takeExact()) return;
        const sendAt = later.take();
        if (sendAt === false || (sendAt && !body.text.trim() && attachments.files.length === 0 && attachments.pending.length === 0)) return;
        send(body.text.trim(), body.html, sendAt);
        choices.clear();
        later.close();
      }}>
        {sending}
        {commands.list}
        <MessageEditor key={start.key} html={body.html} initialHtml={start.html} ref={editor} label={t("posts.message")} placeholder={t("posts.threadPlaceholder")} mentionItems={mentionItems} enterSends
          onFiles={onUpload ? attachments.attach : undefined} showToolbar={format.on}
          onChange={(html, text) => setBody({ html, text })} onSubmit={() => form.current?.requestSubmit()} {...shareContact.editorProps} />
        {shareContact.dialog}
        <AttachmentChips attachments={attachments} />
        <div className="bc-post-new-actions">
          {format.button}{markdown}{emoji.button}{sticker.button}{clip.button}{later.button}{choices.buttons}
          {onUpload && <label className="bc-chat-action bc-post-attach"><PaperClipOutlined aria-hidden="true" />{t("posts.attach")}
            <input type="file" multiple className="bc-teams-sr" onChange={(event) => {
              const chosen = Array.from(event.target.files ?? []);
              event.target.value = "";
              attachments.attach(chosen);
            }} /></label>}
          {cloudFiles && <CloudAttach cloud={cloudFiles} attachments={attachments} />}
          {onCreatePoll && <button type="button" className="bc-chat-action" onClick={onCreatePoll}>{t("poll.new")}</button>}
          {onPraise && <button type="button" className="bc-chat-action" onClick={onPraise}>{t("praise.title")}</button>}
          <button type="submit" className="bc-people-primary" disabled={busy || (!body.text.trim() && attachments.files.length === 0 && attachments.pending.length === 0)} aria-label={t(later.active ? "composer.schedule" : "posts.send")}><SendOutlined aria-hidden="true" /></button>
        </div>
        {emoji.picker}{sticker.picker}{clip.recorder}{choices.note}{later.field}
        {(later.error || error || sticker.error || attachments.failed) && <p className="bc-composer-error" role="alert">{later.error ?? error ?? sticker.error ?? attachments.failed}</p>}
      </form>}
    </div>
    {thread && <aside className="bc-thread-panel" aria-label={t("posts.thread")}>
      <header><h3>{t("posts.thread")}</h3>
        {/* Following a thread lands its replies in the feed, as following a post does (T-082). */}
        {onFollow && <button type="button" className="bc-post-reply-link" aria-pressed={Boolean(thread.following)}
          onClick={() => void onFollow(thread.postId, !thread.following)}>{t(thread.following ? "posts.following" : "posts.follow")}</button>}
        {onPin && <button type="button" className="bc-post-reply-link" aria-pressed={pinnedIds?.has(thread.postId) === true}
          onClick={() => void onPin(thread.postId, !pinnedIds?.has(thread.postId))}>{t(pinnedIds?.has(thread.postId) ? "posts.unpin" : "posts.pin")}</button>}
        <button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={() => setOpen(null)}><CloseOutlined aria-hidden="true" /></button></header>
      <PostHeading item={thread} />
      <MessageBlock postId={thread.postId} message={thread.post} actions={actions} root />
      <ul className="bc-post-replies" aria-label={t("posts.replies")}>{thread.replies.map((reply) => <li key={reply.id}>
        <MessageBlock postId={thread.postId} message={reply} actions={actions} />
      </li>)}</ul>
      {thread.repliesLimited && <RepliesLimited author={nameOf(thread.post.senderId)} />}
      {mayReply(thread, canReply) && <ReplyBox key={thread.postId} postId={thread.postId} drafts={drafts} onReply={onReply} startOpen mentionItems={mentionItems} offerChannel={canPost}
        onUpload={onUpload} cloudFiles={cloudFiles} onSchedule={scheduled?.onSchedule} onMeetNow={onMeetInPost && !thread.meetingLive ? () => onMeetInPost(thread.postId) : undefined} />}
    </aside>}
  </div>;
}

function ChannelPostList({ posts, drafts, loading, nameOf, formatTime, trustOf, canPost, canReply = canPost, otherChannels = [], onUpload, cloudFiles, onPost, onReply, onShowAllReplies, newestFirst, onOrderChange, currentUserId,
  onEdit, onDelete, onOwnerDelete, onBotDelete, onReact, onSave, postLink, onOpenInWindow, mentionItems, onFollow, onPin, pinnedIds, onCreatePoll, onPraise, onJoinMeeting, onMeetInPost, postChannels, newSince, scheduled, older }: ChannelPostsProps) {
  const { t } = useTranslation();
  const actions: MessageActions = { currentUserId, onEdit, onDelete, onOwnerDelete, onBotDelete, onReact, onSave, postLink, onOpenInWindow, nameOf, formatTime, mentionItems, otherChannels, postChannels, trustOf };
  const [composing, setComposing] = useState(false);
  const [subject, setSubject] = useState("");
  const { body, setBody, editor, reset, start, open: openWith } = useBody();
  const [announcement, setAnnouncement] = useState<string | null>(null);
  const [alsoIn, setAlsoIn] = useState<Set<string> | null>(null);
  const [bannerImage, setBannerImage] = useState<DraftFile | null>(null);
  const attachments = useAttachments(onUpload, cloudFiles?.copy);
  const choices = usePostOptions();
  const kept = useKeptDraft(drafts, null, { subject, ...body, ...filesOf(attachments), ...choices.options, ...(announcement ? { color: announcement } : {}),
    ...(announcement && bannerImage ? { banner: bannerImage } : {}), ...(alsoIn?.size ? { alsoIn: [...alsoIn] } : {}) }, (draft) => {
    setSubject(draft.subject); openWith(draft.html, draft.text); attachments.restore(draft.files); choices.restore(draft);
    setAnnouncement(draft.color ?? null); setBannerImage(draft.banner ?? null);
    // Only channels a post may still go to.
    const channels = (draft.alsoIn ?? []).filter((id) => otherChannels.some((channel) => channel.id === id));
    setAlsoIn(channels.length > 0 ? new Set(channels) : null);
    setComposing(true);
  });
  attachments.added.current = kept.added;
  const written = body.text.trim() || subject.trim() || attachments.files[0]?.name;
  const background = useBackgroundSends(kept);
  const emptyBox = () => { setSubject(""); reset(); setAnnouncement(null); setBannerImage(null); setAlsoIn(null); choices.clear(); attachments.clear(); setComposing(false); };
  const startOver = () => { kept.forget(); emptyBox(); };
  const shareContact = useShareContact(editor, findPeople);
  const form = useRef<HTMLFormElement>(null);
  const fileDrop = useFileDrop<HTMLFormElement>(onUpload ? attachments.attach : undefined);
  const format = useFormatBar();
  const markdown = useMarkdownButton();
  const emoji = useEmojiButton(editor);
  const [uploading, setUploading] = useState(false);
  const withFiles = attachments.files.length > 0 || attachments.pending.length > 0;
  // Files stay in one channel (T-1003): Microsoft names only messages and announcements for several, and advises a link for a file.
  const filesStay = withFiles && Boolean(alsoIn?.size);
  // A post for several channels goes now: each channel has its own rules, and one of them could refuse it later.
  const later = useSendLater(scheduled?.onSchedule !== undefined && alsoIn === null);
  const sendAt = useRef<string | null>(null);
  const publish = (value: string, html: string | null, fileIds: string[], at: string | null) => {
    if (at) return scheduled!.onSchedule!({ postId: null, subject: subject.trim() || null, text: value, html, sendAt: at, attachmentIds: fileIds,
      announcementColor: announcement, announcementImageId: announcement ? bannerImage?.id ?? null : null, ...choices.options });
    return onPost(subject.trim() || null, value, announcement, [...(alsoIn ?? [])],
      fileIds, html, ...postExtras(announcement && bannerImage ? bannerImage.id : null, choices.options));
  };
  const { error, busy, send } = useSend(async (value, html) => publish(value, html, await attachments.ready(), sendAt.current));
  const sticker = useStickerButton((text, html) => onPost(null, text, null, [], [], html));
  const clip = useClipButton(editor, onUpload ? attachments.attach : undefined);
  const commands = useChannelCommands(body.text, reset, editor, clip.open, later.open);
  const uploadBanner = async (chosen: FileList | null) => {
    const file = chosen?.[0];
    if (!file || !onUpload) return;
    setUploading(true);
    try { setBannerImage({ id: await onUpload(file), name: file.name }); } finally { setUploading(false); }
  };
  const ordered = newestFirst ? posts : [...posts].reverse();
  const newLine = useNewLine(ordered, newSince, currentUserId ?? undefined, newestFirst);
  const composer = canPost && (composing
    ? <form ref={form} className={`bc-post-new${fileDrop.over ? " bc-file-over" : ""}`} aria-label={t("posts.new")} {...fileDrop.props} onKeyDown={(event) => { format.onKeyDown(event); clip.onKeyDown(event); choices.onKeyDown(event); }} onSubmit={(event) => {
      event.preventDefault();
      if (commands.takeExact()) return;
      const at = later.take();
      if (at === false) return;
      sendAt.current = at;
      if (attachments.pending.length > 0) {
        // Its files are still uploading: the post goes when they are in, and another may be written meanwhile (T-1035).
        const text = body.text.trim();
        const html = body.html;
        background.start({ subject: subject.trim(), text, html, ...choices.options, ...(announcement ? { color: announcement } : {}), ...(announcement && bannerImage ? { banner: bannerImage } : {}) },
          attachments.leave(), (fileIds) => publish(text, html, fileIds, at));
        later.close();
        emptyBox();
        return;
      }
      void send(body.text.trim(), body.html).then((sent) => { if (sent) { later.close(); startOver(); } });
    }}>
      <label className="bc-team-toggle"><input type="checkbox" checked={announcement !== null} onChange={(event) => setAnnouncement(event.target.checked ? "blue" : null)} />{t("posts.announcement")}</label>
      {announcement !== null && <fieldset className="bc-post-colors"><legend>{t("posts.bannerColor")}</legend>
        {ANNOUNCEMENT_COLORS.map((color) => <label key={color} className={`bc-post-swatch bc-banner-${color}`}>
          <input type="radio" name="bc-announcement-color" checked={announcement === color} onChange={() => setAnnouncement(color)} /><span>{t(`posts.color.${color}`)}</span></label>)}
      </fieldset>}
      {announcement !== null && onUpload && <p className="bc-post-banner-upload">
        <label className="bc-chat-action"><PaperClipOutlined aria-hidden="true" />{t(bannerImage ? "posts.bannerImageChange" : "posts.bannerImage")}
          <input type="file" accept="image/png,image/jpeg,image/gif,image/webp" className="bc-teams-sr" disabled={uploading}
            onChange={(event) => { void uploadBanner(event.target.files); event.target.value = ""; }} /></label>
        {bannerImage && <span>{bannerImage.name} <button type="button" aria-label={t("posts.removeFile", { name: bannerImage.name })}
          onClick={() => setBannerImage(null)}><CloseOutlined aria-hidden="true" /></button></span>}
      </p>}
      <input aria-label={t(announcement ? "posts.headline" : "posts.subject")} placeholder={t(announcement ? "posts.headline" : "posts.subject")} value={subject} maxLength={200} disabled={busy}
        className={announcement ? `bc-post-headline-input bc-banner-${announcement}` : undefined} onChange={(event) => setSubject(event.target.value)} />
      {commands.list}
      <MessageEditor key={start.key} html={body.html} initialHtml={start.html} disabled={busy} ref={editor} label={t("posts.message")} placeholder={t("posts.message")} mentionItems={mentionItems}
        onFiles={onUpload ? attachments.attach : undefined} showToolbar={format.on}
        onChange={(html, text) => setBody({ html, text })} onSubmit={() => form.current?.requestSubmit()} {...shareContact.editorProps} />
      {shareContact.dialog}
      <AttachmentChips attachments={attachments} />
      {alsoIn !== null && <fieldset className="bc-team-choice"><legend>{t("posts.crossPostTo")}</legend>
        {otherChannels.map((channel) => <label key={channel.id}><input type="checkbox" checked={alsoIn.has(channel.id)}
          onChange={(event) => setAlsoIn((current) => { const next = new Set(current); if (event.target.checked) next.add(channel.id); else next.delete(channel.id); return next; })} />{channel.label}</label>)}
      </fieldset>}
      {filesStay && <p className="bc-composer-error" role="alert">{t("posts.crossPostNoFiles")}</p>}
      {choices.note}{later.field}
      <div className="bc-post-new-actions">
        {format.button}{markdown}{emoji.button}{sticker.button}{clip.button}{later.button}{choices.buttons}
        {onUpload && <label className="bc-chat-action bc-post-attach"><PaperClipOutlined aria-hidden="true" />{t("posts.attach")}
          <input type="file" multiple className="bc-teams-sr" onChange={(event) => { attachments.attach(event.target.files ? Array.from(event.target.files) : null); event.target.value = ""; }} /></label>}
        {cloudFiles && <CloudAttach cloud={cloudFiles} attachments={attachments} />}
        {otherChannels.length > 0 && (alsoIn !== null || !withFiles) && !later.active && <label className="bc-team-toggle bc-post-cross"><input type="checkbox" checked={alsoIn !== null}
          onChange={(event) => setAlsoIn(event.target.checked ? new Set() : null)} />{t("posts.crossPost")}</label>}
        {onCreatePoll && <button type="button" className="bc-chat-action" onClick={onCreatePoll}>{t("poll.new")}</button>}
        {onPraise && <button type="button" className="bc-chat-action" onClick={onPraise}>{t("praise.title")}</button>}
        {written && drafts && <button type="button" className="bc-chat-action" disabled={busy} onClick={startOver}>{t("posts.discardDraft")}</button>}
        {/* Closing keeps what is written: the editor opens with it again. */}
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => { openWith(body.html, body.text); setComposing(false); }}>{t(written && drafts ? "posts.closeDraft" : "posts.cancel")}</button>
        <button type="submit" className="bc-people-primary" disabled={busy || uploading || filesStay || (!body.text.trim() && !withFiles) || (announcement !== null && !subject.trim())}>{t(later.active ? "composer.schedule" : "posts.publish")}</button>
      </div>
      {emoji.picker}{sticker.picker}{clip.recorder}
      {(later.error || error || sticker.error || attachments.failed) && <p className="bc-composer-error" role="alert">{later.error ?? error ?? sticker.error ?? attachments.failed}</p>}
    </form>
    : <button type="button" className="bc-post-start" onClick={() => setComposing(true)}><MessageOutlined aria-hidden="true" />{written ? t("posts.continueDraft", { text: written.slice(0, 60) }) : t("posts.start")}</button>);
  return <div className="bc-posts" data-newest-first={newestFirst || undefined}>
    <div className="bc-posts-toolbar">
      <label>{t("posts.order")} <select value={newestFirst ? "top" : "bottom"} onChange={(event) => onOrderChange(event.target.value === "top")}>
        <option value="top">{t("posts.newestTop")}</option><option value="bottom">{t("posts.newestBottom")}</option>
      </select></label>
    </div>
    {newestFirst && composer}
    {newestFirst && background.list}
    {scheduled && <ScheduledPosts {...scheduled} formatTime={formatTime} mentionItems={mentionItems} />}
    {loading ? <p className="bc-teams-status">{t("app.loading")}</p> : posts.length === 0 ? <div className="bc-teams-empty"><h3>{t("posts.emptyTitle")}</h3><p>{t("posts.emptyBody")}</p></div>
      : <PostList newestFirst={newestFirst} since={newSince ?? null} className="bc-post-list">{!newestFirst && older?.more && older.gap === null && <OlderPosts key="older" older={older} loaded={posts.length} />}{ordered.map((item) => <Fragment key={item.postId}>
        {newestFirst && older?.more && older.gap === item.postId && <OlderPosts older={older} loaded={posts.length} />}<li>{item.postId === newLine.before && newLine.element}{isNotice(item.post) ? <Notice message={item.post} nameOf={nameOf} formatTime={formatTime} /> : <>
        <article className="bc-post" aria-label={item.subject ?? t("posts.untitled", { name: nameOf(item.post.senderId) })}>
          <PostHeading item={item} />
          {item.meetingId && <p className="bc-post-meeting"><span>{t(item.meetingLive ? "posts.meetingOn" : "posts.meetingOver")}</span>
            {item.meetingLive && onJoinMeeting && <button type="button" className="bc-people-primary" onClick={() => onJoinMeeting(item.postId)}>{t("meeting.join")}</button>}</p>}
          <MessageBlock postId={item.postId} message={item.post} actions={actions} root />
          {newLine.newRepliesNote(item)}
          {item.replyCount > item.replies.filter((reply) => !reply.isDeleted).length && <button type="button" className="bc-post-reply-link" onClick={() => onShowAllReplies(item.postId)}>
            {t("posts.showReplies", { count: item.replyCount })}</button>}
          {item.replies.length > 0 && <ul className="bc-post-replies" aria-label={t("posts.replies")}>{item.replies.map((reply) => <li key={reply.id}>
            <MessageBlock postId={item.postId} message={reply} actions={actions} />
          </li>)}</ul>}
          {item.repliesLimited && <RepliesLimited author={nameOf(item.post.senderId)} />}
          <div className="bc-post-foot">
          {mayReply(item, canReply) && <ReplyBox postId={item.postId} drafts={drafts} onReply={onReply} mentionItems={mentionItems} onUpload={onUpload} cloudFiles={cloudFiles}
            onSchedule={scheduled?.onSchedule} onMeetNow={onMeetInPost && !item.meetingLive ? () => onMeetInPost(item.postId) : undefined} />}
          {onFollow && <button type="button" className="bc-post-reply-link" aria-pressed={Boolean(item.following)}
            onClick={() => void onFollow(item.postId, !item.following)}>{t(item.following ? "posts.following" : "posts.follow")}</button>}
          {pinnedIds?.has(item.postId) && !onPin && <span className="bc-post-pinned">{t("posts.pinned")}</span>}
          {onPin && <button type="button" className="bc-post-reply-link" aria-pressed={pinnedIds?.has(item.postId) === true}
            onClick={() => void onPin(item.postId, !pinnedIds?.has(item.postId))}>{t(pinnedIds?.has(item.postId) ? "posts.unpin" : "posts.pin")}</button>}
          </div>
        </article></>}
      </li>{!newestFirst && older?.more && older.gap === item.postId && <OlderPosts older={older} loaded={posts.length} />}</Fragment>)}
        {newestFirst && older?.more && older.gap === null && <OlderPosts key="older" older={older} loaded={posts.length} />}</PostList>}
    {!newestFirst && background.list}
    {!newestFirst && composer}
  </div>;
}
