import "./NewMessagesLine.css";
import { PaneDivider, usePaneWidth } from "../../layout/PaneDivider";
import { PresenceDot } from "../../presence/PresenceDot";
import { PeerStatusNote } from "../../presence/PeerStatusNote";
import { EyeOutlined, PlusOutlined, InfoCircleOutlined, ArrowLeftOutlined, DesktopOutlined, CheckOutlined, CloseOutlined, EditOutlined, FolderOutlined, FormOutlined, MessageOutlined, TeamOutlined, MutedOutlined, MoreOutlined, PaperClipOutlined, PushpinOutlined, SearchOutlined, PhoneOutlined, VideoCameraOutlined, ExportOutlined, DownOutlined, RightOutlined } from "@ant-design/icons";
import { type DragEvent, Fragment, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ChatComposer, type ComposedMessage, type ComposerCommand } from "./ChatComposer";
import { ChatMessageItem, type MessageActions } from "./ChatMessageItem";
import { ChatAvatar } from "./ChatAvatar";
import { ForwardBar, MAX_FORWARD } from "./ForwardBar";
import type { ForwardedView } from "./ForwardedCopies";
import { ImageShareContext } from "./Attachments";
import { ImageLightbox, LightboxContext, type LightboxImage } from "./Lightbox";
import { ScheduledList, type ScheduledView } from "./ScheduledList";
import type { MentionItem } from "./RichEditor";
import { highlightMatches } from "./searchHighlight";
import { intoView } from "./intoView";
import "./ChatWorkspace.css";
import type { TrustKind } from "./TrustBadge";
import { ExternalRequestBar } from "./ExternalRequestBar";
import { useSession } from "../../store/session";
import { formatListTime } from "../../format";
import type { FileHit, Person } from "../../api/types";

export interface ConversationSummary {
  id: string; title: string; subtitle?: string; readOnlyNotice?: string;
  pinned?: boolean; muted?: boolean; unread?: boolean; meeting?: boolean;
  /** When its newest message was written. */
  lastAt?: string | null;
  /** An unread message names me with @ (T-322): marked apart from plain unread chats. */
  mentioned?: boolean;
  /** A group chat, which has a member list. */
  group?: boolean;
  /** A one-on-one chat, whose history I may remove for me only (T-478). */
  direct?: boolean;
  imageVersion?: string | null;
  /** The other person of a one-on-one chat, whose presence shows by the avatar. */
  presenceUserId?: string | null;
  /** A chat someone of another organisation started (T-239): a message request to answer, or a person blocked. */
  externalRequest?: "pending" | "blocked";
  /** A message request that may be impersonation (T-330): a high-risk warning, and accepting asks once more. */
  externalRisk?: boolean;
  /** The request is from someone in my organisation (T-743), not another organisation. */
  requestFromColleague?: boolean;
  /** "More options > Block" / "Unblock" in the chat list (T-743, T-239): a one-on-one chat I may block. */
  blockable?: boolean;
}
export type ListAction = "pin" | "unpin" | "hide" | "mute" | "unmute" | "markUnread" | "removeHistory" | "leave" | "leaveRemoveHistory" | "block" | "unblock";
/** Changes to the user's own sections of the chat list. */
export type SectionAction =
  | { type: "create"; conversationId?: string }
  | { type: "rename"; id: string }
  | { type: "delete"; id: string }
  | { type: "move"; id: string; direction: -1 | 1 }
  | { type: "reorder"; ids: string[] }
  | { type: "assign"; conversationId: string; sectionId: string | null }
  | { type: "order"; sectionId: string; conversationIds: string[] };
/** Who or what a chat's avatar stands for (T-950). */
const avatarOf = (chat: ConversationSummary) => ({
  person: chat.direct ? { id: chat.presenceUserId ?? chat.id, name: chat.title } : undefined,
  kind: chat.group ? "group" as const : chat.meeting ? "meeting" as const : undefined,
});
/** The drag data type of a channel from the chat list's "Teams and channels" block: "teamId:channelId". */
export const CHANNEL_DRAG = "application/x-bluechat-channel";

type ListFilter = "all" | "unread" | "chats" | "meetings" | "muted" | "channels";
/** The chat list's width in rem: the default, and how narrow or wide it may be dragged (T-417). */
const LIST_WIDTH_KEY = "bc.chat.listWidth";
const FOLDED_KEY = "bc.chat.foldedSections";
const UNREAD_ONLY_KEY = "bc.chat.unreadOnlySections";
const readIds = (key: string) => {
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(key) ?? "[]");
    return new Set(Array.isArray(kept) ? kept.filter((id): id is string => typeof id === "string") : []);
  } catch {
    return new Set<string>();
  }
};
const FILTERS: ListFilter[] = ["all", "unread", "chats", "meetings", "muted"];
/** A system view is a centred notice (people added, removed, chat renamed) without an author. */
export interface ReactionView { emoji: string; count: number; mine: boolean;
  /** Who reacted, by name (T-425), shown on the reaction. */ people?: string[]; /** Their ids, in the same order (T-975). */ ids?: string[] }
export interface ChatMessageView {
  id: string; author: string; text: string; files: string[]; own: boolean;
  /** Whose message (not for an app's): their name opens their profile card (T-344). */
  authorId?: string;
  sentAt?: string;
  /** The author is a guest or from another organisation (T-329). */
  authorTrust?: TrustKind;
  /** Written in a meeting by someone without an account (T-1001). */
  guest?: boolean;
  /** Sanitised rich body; when absent the text is shown as is. */
  html?: string;
  /** Files sent with the message. */
  attachments?: { fileId: string; name: string; size: number; contentType: string; inline: boolean }[];
  system?: boolean; edited?: boolean; deleted?: boolean; reactions?: ReactionView[];
  quote?: { author: string; text: string; deleted: boolean };
  importance?: "important" | "urgent";
  /** Preview of the first link, once loaded. */
  preview?: { url: string; title: string | null; description: string | null; siteName: string | null;
    /** Where BlueChat's copy of the page image is, when there is one. */
    image?: { conversationId: string; messageId: string } };
  /** A poll sent as this message (T-041). */
  poll?: import("../../api/polls").PollInfo | null;
  /** Delivery state of the user's own message when read receipts apply. */
  status?: "sent" | "seen";
  forwarded?: ForwardedView[];
  /** An Adaptive Card shown instead of the body (T-042), and the app it came through (T-210). */
  card?: Record<string, unknown> | null;
  via?: string | null;
  byApp?: boolean;
  /** Removed by the organisation's retention policy (T-250). */
  purged?: boolean;
  /** A system notice's link (a ready recording, T-174). */
  link?: { href: string; label: string; recordingId?: string };
  /** The room this meeting should check in to (T-1049), while nobody has. */
  roomCheckIn?: { meetingId: string; startAt: string };
}
/** A saved message as listed in the saved view. */
/** `open` and `unsave` replace the defaults for a channel message (T-027), which opens in its channel. */
export interface SavedView { id: string; conversationId: string; conversationTitle: string; author: string; text: string; deleted: boolean;
  open?: () => void; unsave?: () => void | Promise<void> }

export type SavedWhere = "All" | "Chats" | "Channels";

interface ChatWorkspaceProps extends MessageActions {
  conversations: ConversationSummary[];
  selectedId: string | null;
  messages: ChatMessageView[];
  onSelect?: (id: string) => void;
  /** Back to the list on a phone: the chat is no longer open, so what comes in it stays unread (BUG-182). */
  onBack?: () => void;
  onSend?: (message: ComposedMessage) => void | Promise<void>;
  onTyping?: () => void | Promise<void>;
  onListAction?: (id: string, action: ListAction) => void | Promise<void>;
  /** Deletes a group chat request from outside the organisation (T-744): leaves the chat and removes it for me. */
  onDeleteRequest?: (id: string) => void;
  /** My incoming webhooks into this chat (T-210). */
  onWebhooks?: (conversationId: string) => void;
  /** My workflows in this chat (T-911). */
  onWorkflows?: (conversationId: string) => void;
  workflowsOn?: MessageActions["workflowsOn"];
  /** A group chat's bots (T-212). */
  onBots?: (conversationId: string) => void;
  /** The user's hidden chats; searching the list finds them and offers to unhide (Microsoft: unhide from search). */
  hiddenChats?: { id: string; title: string }[];
  onUnhide?: (id: string) => void | Promise<void>;
  /** Whether the list search box has text, so hidden chats are only loaded while someone searches. */
  onListSearching?: (searching: boolean) => void;
  /** New order of the pins after one was dragged onto another (the menu's Move up/down does the same by keyboard). */
  onReorderPinned?: (ids: string[]) => void | Promise<void>;
  /** Moves a pinned chat one place up (-1) or down (1) among the pins. */
  onMovePinned?: (id: string, direction: -1 | 1) => void | Promise<void>;
  /** The message pinned for everyone in the selected chat. */
  pinnedMessage?: { author: string; text: string; sequence?: number; id?: string } | null;
  onUnpin?: () => void | Promise<void>;
  /** Answers an external chat's request: accept (or unblock) with false, block with true (T-239). */
  onAnswerExternal?: (blocked: boolean) => void;
  /** Block a request that looks like impersonation and report their latest message (T-330). */
  onBlockAndReport?: () => Promise<void>;
  /** The message the composer is answering. */
  replyingTo?: { author: string; text: string } | null;
  onCancelReply?: () => void;
  saved?: SavedView[] | null;
  /** Message reminders (T-046): the Reminders view in the list, with the number due, and "Remind me" on messages. */
  /** Quick views (T-047): the section above the list, and the open view's list shown instead of the chats (Saved stays `saved`). */
  quickViews?: { section: ReactNode; panel: ReactNode | null };
  reminders?: { open: boolean; due: number; onToggle: () => void; panel: ReactNode; onSet: (messageId: string, at: Date) => Promise<{ dueAt: string }> };
  /** More saved messages exist past the ones shown. */
  hasMoreSaved?: boolean;
  onLoadMoreSaved?: () => void;
  onToggleSaved?: () => void;
  onUnsave?: (conversationId: string, messageId: string) => void | Promise<void>;
  /** Saved messages from chats, channels or both (T-027). */
  savedWhere?: SavedWhere;
  onSavedWhereChange?: (where: SavedWhere) => void;
  /** Saved draft of the selected chat; the composer opens with it once drafts have loaded. */
  draft?: { html: string; importance: number } | null;
  /** See ChatComposer: the saved draft of the selected chat went away elsewhere. */
  draftClearedSignal?: number;
  draftsReady?: boolean;
  onDraftChange?: (text: string, importance: number, html: string, revision: number) => void;
  /** People who can be mentioned with @ in the selected chat. */
  mentionItems?: MentionItem[];
  /** The user's scheduled messages in the selected chat. */
  scheduled?: ScheduledView[];
  /** Changes the text or the time of a scheduled message. */
  onUpdateScheduled?: (id: string, text: string, sendAt: Date) => Promise<void>;
  onSchedule?: (message: ComposedMessage, sendAt: Date) => void | Promise<void>;
  /** Offers making a poll in the selected chat (T-041). */
  onCreatePoll?: () => void;
  /** Offers sending praise in the selected chat (T-537). */
  onPraise?: () => void;
  onCancelScheduled?: (id: string) => void | Promise<void>;
  /** The user's sections, in order; chats not in any section (and not pinned) are listed after them. */
  sections?: { id: string; name: string; conversationIds: string[] }[];
  onSectionAction?: (action: SectionAction) => void | Promise<void>;
  /** Forwards the chosen messages (in chat order) to another chat with an optional note. */
  onForward?: (chosen: { messageId: string; fileIds: string[] }[], targetConversationId: string, note: string) => void | Promise<void>;
  /** Shares one image of this chat to another chat or channel, as a copy with an optional note (T-542). */
  onShareImage?: (fileId: string, targetId: string, note: string) => Promise<void>;
  /** "Copy link" on a message (T-354). */
  onCopyLink?: (id: string) => Promise<unknown>;
  /** Deleting a bot's message (T-631). */
  onDeleteBot?: (id: string) => void | Promise<void>;
  onDeleteAny?: (id: string) => void | Promise<void>;
  /** The meeting turned off copying its chat (T-595): text cannot be selected, copied or cut. */
  copyOff?: boolean;
  /** Channels offered as forward targets after the chats (T-024); their ids are `channel:<team>:<channel>`. */
  forwardChannels?: { id: string; title: string }[];
  /** Starts a new chat (shows the button in the list header). */
  onNewChat?: () => void;
  /** Under the list while there is nobody in it yet (T-995). */
  firstUse?: ReactNode;
  /** "New chat" (T-993), in place of the conversation until the chat is started. */
  newChatPane?: ReactNode;
  /** The combined view (T-015): teams and their channels under the chats. */
  channelsSection?: ReactNode;
  /** Shown in the main pane instead of a chat: a channel opened from the combined list (T-015). */
  mainOverride?: ReactNode;
  /** A channel filed in a section (T-014, chats and channels together): how it shows there; null when it is not a channel. */
  sectionChannel?: (id: string) => ReactNode;
  /** A channel dragged onto a section (its drag data is CHANNEL_DRAG, "teamId:channelId"). */
  onDropChannel?: (teamId: string, channelId: string, sectionId: string) => void;
  /** Bytes of the files being sent, while they upload. */
  uploadProgress?: { sent: number; total: number } | null;
  /** Messages whose files are uploading in the background (T-314), each with its progress, or failed with a retry. */
  /** Marks every chat read (T-319): a button by the list title, and Shift+Enter while the list has the focus. */
  onMarkAllRead?: () => void;
  uploads?: { id: string; names: string[]; sent: number; total: number; failed: boolean; onRetry: () => void; onDismiss: () => void }[];
  onReadBy?: (id: string) => Promise<string[]>;
  onCardAction?: MessageActions["onCardAction"];
  /** Opens the chat's Files tab. */
  onShowFiles?: () => void;
  /** Opens this chat on its own in another window (T-351); absent in that window itself. */
  onPopOut?: () => void;
  /** Starts (or joins) a call in the selected chat (T-130). */
  onCall?: (video: boolean) => void;
  /** Shares my screen with the chat: a call by voice with my screen in it (T-477). */
  onShareScreen?: () => void;
  /** Tabs of the open chat (T-043): the conversation, its files, its photos. */
  tab?: ChatTab;
  onTabChange?: (tab: ChatTab) => void;
  /** After the built-in tabs: the chat's website tabs and "+" (T-043). */
  tabsExtra?: ReactNode;
  /** Content of the Files or Photos tab. */
  tabContent?: ReactNode;
  /** Opens the members panel of a group chat. */
  onShowMembers?: () => void;
  /** More commands for the composer's "/" menu, from the page (T-114). */
  composerCommands?: ComposerCommand[];
  /** Shown above the messages, for example the members panel. */
  threadPanel?: ReactNode;
  /** "Open Chat details" / "Close chat details" (T-749), also Alt+P ("Toggle details pane"). */
  onToggleDetails?: () => void;
  /** People in the organisation, for sharing a contact from the @ list (T-750). */
  findPeopleToShare?: (query: string) => Promise<Person[]>;
  detailsOpen?: boolean;
  /** A group chat's shared notes (T-1023). */
  onToggleNotes?: () => void;
  notesOpen?: boolean;
  /** Paging of the thread window. */
  hasOlder?: boolean;
  hasNewer?: boolean;
  onLoadOlder?: () => void;
  onLoadNewer?: () => void;
  /** Shown after jumping to an older message. */
  onJumpLatest?: () => void;
  /** Shown when the first unread message is not on screen. */
  unreadJump?: () => void;
  /** The first message that was unread when the chat opened, when it is loaded: Ctrl+J goes there (T-426). */
  firstUnreadId?: string | null;
  /** Message to scroll to and highlight. */
  focusMessageId?: string | null;
  /** Search in the selected chat; null when closed. */
  search?: { query: string; results: { id: string; sequence: number; author: string; text: string; when: string; files?: string[] }[]; loading: boolean; hasAttachment?: boolean } | null;
  onSearchChange?: (query: string | null) => void;
  /** Keep only messages with files; with it on, an empty query lists every message with files. */
  onSearchFilesChange?: (hasAttachment: boolean) => void;
  /** Sender, dates and kind of file (T-312), with the people to choose the sender from. */
  searchFilters?: SearchFilters;
  onSearchFiltersChange?: (filters: SearchFilters) => void;
  /** The message box of this chat takes the cursor when it opens (T-935). */
  focusComposer?: boolean;
  searchPeople?: { id: string; name: string }[];
  onJumpTo?: (sequence: number, id: string) => void;
  /** Whether the reader is at the newest message, or has scrolled up to read older ones (BUG-317). */
  onAtNewest?: (at: boolean) => void;
  /** An urgent message waiting to be read, shown above the thread. */
  urgentAlert?: { conversationId: string; text: string } | null;
  unavailable?: boolean;
  loading?: boolean;
  /** The open chat's messages are on their way; the list of chats stays as it is (BUG-153). */
  loadingMessages?: boolean;
  attachmentsEnabled?: boolean;
  /** Lists files already in BlueChat for "Attach files" (T-335). */
  loadCloudFiles?: () => Promise<FileHit[]>;
  typingText?: string;
  previewHint?: string;
}

/** Presentation and interaction only: callers supply conversations, messages and delivery. */
/** The open tab of a chat: its messages, files, photos, or an app's tab (`app:<tab id>`, D87). */
export type ChatTab = "chat" | "files" | "photos" | "links" | `app:${string}`;
const CHAT_TABS: ChatTab[] = ["chat", "files", "photos", "links"];

/** Whether the in-chat search has too little to run: two characters, or nothing at all while only files are wanted. */
function searchTooShort(search: { query: string; hasAttachment?: boolean; filters?: SearchFilters }): boolean {
  const length = search.query.trim().length;
  return search.hasAttachment || hasFilters(search.filters) ? length === 1 : length < 2;
}

/** Find-in-chat filters (T-312): one sender, a day range (dates as yyyy-mm-dd, both days included) and a kind of file. */
export interface SearchFilters { senderId?: string; from?: string; to?: string; fileType?: string }
export const SEARCH_FILE_TYPES = ["image", "video", "audio", "pdf", "document", "spreadsheet", "presentation"] as const;
export function hasFilters(filters?: SearchFilters): boolean {
  return Boolean(filters && (filters.senderId || filters.from || filters.to || filters.fileType));
}

/** The browser can let me pick a screen to share (not on most phones). */
const canPickScreen = () => typeof navigator !== "undefined" && typeof navigator.mediaDevices?.getDisplayMedia === "function";

export function ChatWorkspace({ conversations, selectedId, messages, onSelect, onBack, onSend, workflowsOn, onTyping, onEdit, onDelete, onRestore, onReact, onReply, onPin, onSave, onForward, onShareImage, onCopyLink, onDeleteBot, onDeleteAny, copyOff = false, forwardChannels, findPeopleToShare, onToggleDetails, detailsOpen, onToggleNotes, notesOpen, onDeleteRequest, onListAction, onWorkflows, onWebhooks, onBots, onReorderPinned, onMovePinned, hiddenChats = [], onUnhide, onListSearching, pinnedMessage, onUnpin, onAnswerExternal, onBlockAndReport, replyingTo, onCancelReply, saved, reminders, quickViews, hasMoreSaved, onLoadMoreSaved, onToggleSaved, onUnsave, savedWhere = "All", onSavedWhereChange, draft, draftClearedSignal, draftsReady = true, onDraftChange, mentionItems, scheduled, onSchedule, onPraise, onCreatePoll, onCancelScheduled, onUpdateScheduled, urgentAlert, sections = [], onSectionAction, onNewChat, newChatPane, firstUse, channelsSection, mainOverride, sectionChannel, onDropChannel, uploadProgress, uploads = [], onMarkAllRead, onReport, onReadBy, onCardAction, onShowFiles, onPopOut, onShareScreen, onCall, tab = "chat", onTabChange, tabsExtra, tabContent, onShowMembers, composerCommands = [], threadPanel, hasOlder, hasNewer, onLoadOlder, onLoadNewer, onJumpLatest, unreadJump, firstUnreadId, focusMessageId, search, onSearchChange, onSearchFilesChange, searchFilters = {}, onSearchFiltersChange, searchPeople = [], onJumpTo, onAtNewest, unavailable = false, loadingMessages, loading = false, attachmentsEnabled = true, loadCloudFiles, typingText, previewHint, focusComposer = false }: ChatWorkspaceProps) {
  const { t, i18n } = useTranslation();
  const [filter, setFilter] = useState("");
  const searching = filter.trim().length > 0;
  useEffect(() => onListSearching?.(searching), [onListSearching, searching]);
  const [listFilter, setListFilter] = useState<ListFilter>("all");
  const [menuFor, setMenuFor] = useState<string | null>(null);
  // "More options > Leave" (T-745): a group or meeting chat, with "remove chat history from your chat and search lists when you leave".
  const [leaving, setLeaving] = useState<{ id: string; title: string; removeHistory: boolean } | null>(null);
  // "Remove chat history" only where my messaging policy lets me delete chats (T-629).
  const deleteChat = useSession((state) => state.me?.deleteChat) !== false;
  const mutedSectionOn = useSession((state) => state.settings.mutedChatsSection) !== false;
  const meetingSectionOn = useSession((state) => state.settings.meetingChatsSection) === true;
  const mutedFirst = useSession((state) => state.settings.systemSectionOrder?.[0] === "muted");
  const [mobileThread, setMobileThread] = useState(Boolean(selectedId));
  const [headerMore, setHeaderMore] = useState(false);
  const overriding = Boolean(mainOverride);
  useEffect(() => { if (overriding) setMobileThread(true); }, [overriding]);
  const threadBody = useRef<HTMLDivElement>(null);
  const nearBottom = useRef(true);
  // Scrolled up to older messages: what comes below is offered with a button, and is not read yet (BUG-317).
  const [away, setAway] = useState(false);
  useEffect(() => onAtNewest?.(!away), [away, onAtNewest]);
  const timeSettings = useSession((state) => state.settings);
  const newestSeen = useRef<string | undefined>(undefined);
  const focused = useRef<string | null>(null);
  const lastTop = useRef(0);
  const previousSelection = useRef(selectedId);
  const selected = conversations.find((conversation) => conversation.id === selectedId);
  const query = filter.trim().toLocaleLowerCase(i18n.language);
  const readOnly = Boolean(selected?.readOnlyNotice || selected?.externalRequest);
  const forwardTargets = [...conversations.filter((conversation) => conversation.id !== selectedId && !conversation.readOnlyNotice)
    .map(({ id, title }) => ({ id, title })), ...(forwardChannels ?? [])];
  // Forwarding picks up to five messages of this chat, then one target chat and an optional note.
  const [forwarding, setForwarding] = useState<string[] | null>(null);
  const [sharingImage, setSharingImage] = useState<{ fileId: string; name: string } | null>(null);
  useEffect(() => setSharingImage(null), [selectedId]);
  // The image viewer walks every shown image of the loaded messages, in chat order (T-317).
  const [viewing, setViewing] = useState<string | null>(null);
  useEffect(() => setViewing(null), [selectedId]);
  const images: LightboxImage[] = messages.flatMap((message) => message.deleted ? [] : (message.attachments ?? [])
    .filter((file) => file.inline && file.contentType.startsWith("image/"))
    .map((file) => ({ fileId: file.fileId, name: file.name, messageId: message.id, author: message.author, screenQr: message.authorTrust !== undefined })));
  useEffect(() => setForwarding(null), [selectedId]);
  const onStartForward = onForward && forwardTargets.length > 0 ? (id: string) => setForwarding([id]) : undefined;
  // Choosing "Reply", with the mouse or R, puts the cursor in the message box (BUG-176).
  const [replyAt, setReplyAt] = useState(0);
  const startReply = onReply && ((id: string) => { onReply(id); setReplyAt((n) => n + 1); });
  const actions: MessageActions = readOnly ? { onSave, onRemind: reminders?.onSet, onReport, onCopyLink } : { workflowsOn, onCopyLink, onDeleteBot, onDeleteAny, onEdit, onDelete, onRestore, onReact, onReply: startReply, onPin, onSave, onStartForward, mentionItems, onReadBy, onCardAction, onRemind: reminders?.onSet, onReport };
  const hiddenMatches = query && onUnhide ? hiddenChats.filter((chat) => chat.title.toLocaleLowerCase(i18n.language).includes(query)) : [];
  const visible = conversations.filter((conversation) => conversation.title.toLocaleLowerCase(i18n.language).includes(query)
    && matches(conversation, listFilter));
  const pinned = visible.filter((conversation) => conversation.pinned);
  const sectionOf = new Map(sections.flatMap((section) => section.conversationIds.map((id) => [id, section.id] as const)));
  const byId = new Map(visible.map((conversation) => [conversation.id, conversation]));
  const unsorted = visible.filter((conversation) => !conversation.pinned && !sectionOf.has(conversation.id));
  // T-011: muted chats gather in their own "Muted" section under the others (the Muted filter lists only them anyway).
  const mutedApart = listFilter === "all" && !query;
  // Meeting chats too (T-311; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-13: "Muted chats and meeting
  // chats are grouped in separate sections"); a muted meeting chat stays under Muted.
  // Each is a system section the person turns on or off and orders in Settings (T-823; Message Center MC1269864, updated 2026-11-05:
  // Muted chats "Enabled by default", Meeting chats "Disabled by default"; "Chats in Favorites or user-created sections are not moved").
  const mutedOn = mutedApart && mutedSectionOn;
  const meetingsOn = mutedApart && meetingSectionOn;
  const inMuted = (conversation: ConversationSummary) => mutedOn && conversation.muted === true;
  const inMeetings = (conversation: ConversationSummary) => meetingsOn && conversation.meeting === true && !inMuted(conversation);
  const others = unsorted.filter((conversation) => !inMuted(conversation) && !inMeetings(conversation));
  const meetingOthers = unsorted.filter(inMeetings);
  const mutedOthers = unsorted.filter(inMuted);
  const [sectionMenu, setSectionMenu] = useState<string | null>(null);
  // Folded sections of the list (T-418), kept on this device: their chats are hidden under the heading.
  const [folded, setFoldedState] = useState<Set<string>>(() => {
    try {
      const kept: unknown = JSON.parse(localStorage.getItem(FOLDED_KEY) ?? "[]");
      return new Set(Array.isArray(kept) ? kept.filter((id): id is string => typeof id === "string") : []);
    } catch {
      return new Set();
    }
  });
  const setFolded = (next: Set<string>) => { setFoldedState(next); localStorage.setItem(FOLDED_KEY, JSON.stringify([...next])); };
  const toggleFolded = (id: string) => { const next = new Set(folded); if (!next.delete(id)) next.add(id); setFolded(next); };
  // Sections that show only their unread chats (T-832; Message Center MC1274550, updated 2026-07-14: "When a section is set to unread only,
  // users will see an eye icon next to the section name"; "Selecting the eye icon opens a list of read chats or channels within that
  // section"; "Users can open read items directly from this list without switching out of unread only view"). Kept on this device.
  const [unreadOnly, setUnreadOnlyState] = useState<Set<string>>(() => readIds(UNREAD_ONLY_KEY));
  const toggleUnreadOnly = (id: string) => {
    const next = new Set(unreadOnly);
    if (!next.delete(id)) next.add(id);
    setUnreadOnlyState(next);
    localStorage.setItem(UNREAD_ONLY_KEY, JSON.stringify([...next]));
  };
  const [readListOf, setReadListOf] = useState<string | null>(null);
  // "Collapse all conversational folders." Alt+Q (T-418): every section folded; with all folded already, all open again (BlueChat's own).
  const foldAll = useRef(() => undefined as void);
  foldAll.current = () => {
    if (sections.length === 0) return;
    setFolded(sections.every((section) => folded.has(section.id)) ? new Set() : new Set(sections.map((section) => section.id)));
  };
  const sectionAct = (action: SectionAction) => { setMenuFor(null); setSectionMenu(null); void onSectionAction?.(action); };
  // All pins in their order, also ones a filter hides, so moving keeps the real neighbours.
  const pinnedIds = conversations.filter((conversation) => conversation.pinned).map((conversation) => conversation.id);
  const act = (id: string, action: ListAction) => { setMenuFor(null); void onListAction?.(id, action); };
  // Dragging a section's heading onto another heading puts the section in that place (the menu does it by keyboard).
  const [draggingSection, setDraggingSection] = useState<string | null>(null);
  const dropSectionOn = (target: string) => {
    const moving = draggingSection;
    setDraggingSection(null);
    if (!moving || moving === target) return;
    const order = sections.map((section) => section.id);
    const ids = order.filter((id) => id !== moving);
    ids.splice(ids.indexOf(target) + (order.indexOf(moving) < order.indexOf(target) ? 1 : 0), 0, moving);
    sectionAct({ type: "reorder", ids });
  };
  // Dragging a pinned chat onto another puts it in that place.
  const [dragging, setDragging] = useState<string | null>(null);
  // A chat that is not pinned can be dropped on a section to move it there, or on the plain list to take it out.
  const draggingChat = dragging !== null && !pinnedIds.includes(dragging) && onSectionAction ? dragging : null;
  const dropTarget = (sectionId: string | null) => draggingChat ? {
    onDragOver: (event: DragEvent) => event.preventDefault(),
    onDrop: (event: DragEvent) => {
      event.preventDefault();
      setDragging(null);
      if ((sectionOf.get(draggingChat) ?? null) !== sectionId) sectionAct({ type: "assign", conversationId: draggingChat, sectionId });
    },
  } : {};
  // A channel from the "Teams and channels" block dropped on a section is filed there (T-014).
  const channelDrop = (sectionId: string) => onDropChannel && !draggingChat ? {
    onDragOver: (event: DragEvent) => { if (event.dataTransfer.types.includes(CHANNEL_DRAG)) event.preventDefault(); },
    onDrop: (event: DragEvent) => {
      const [teamId, channelId] = event.dataTransfer.getData(CHANNEL_DRAG).split(":");
      if (!teamId || !channelId) return;
      event.preventDefault();
      onDropChannel(teamId, channelId, sectionId);
    },
  } : {};
  // Within one section, dropping a chat on another puts it in that place.
  const sameSection = (target: string) => draggingChat !== null && draggingChat !== target && sectionOf.has(target)
    && sectionOf.get(target) === sectionOf.get(draggingChat);
  const dropInSection = (target: string) => {
    const sectionId = sectionOf.get(target)!;
    const current = sections.find((section) => section.id === sectionId)?.conversationIds ?? [];
    const ids = current.filter((id) => id !== draggingChat);
    ids.splice(ids.indexOf(target) + (current.indexOf(draggingChat!) < current.indexOf(target) ? 1 : 0), 0, draggingChat!);
    setDragging(null);
    sectionAct({ type: "order", sectionId, conversationIds: ids });
  };
  const dropOn = (target: string) => {
    if (!dragging || dragging === target || !onReorderPinned || !pinnedIds.includes(dragging)) return;
    const ids = pinnedIds.filter((id) => id !== dragging);
    ids.splice(ids.indexOf(target) + (pinnedIds.indexOf(dragging) < pinnedIds.indexOf(target) ? 1 : 0), 0, dragging);
    setDragging(null);
    void onReorderPinned(ids);
  };
  const item = (conversation: ConversationSummary) => (
    <div className={`bc-chat-conversation-row${dragging === conversation.id ? " is-dragging" : ""}`} key={conversation.id}
      draggable={Boolean(conversation.pinned ? onReorderPinned : onSectionAction)}
      onDragStart={(conversation.pinned ? onReorderPinned : onSectionAction) ? (event) => { event.dataTransfer.effectAllowed = "move"; event.dataTransfer.setData("text/plain", conversation.title); setDragging(conversation.id); } : undefined}
      onDragOver={(conversation.pinned && dragging && pinnedIds.includes(dragging)) || sameSection(conversation.id) ? (event) => event.preventDefault() : undefined}
      onDrop={conversation.pinned && dragging ? (event) => { event.preventDefault(); dropOn(conversation.id); }
        : sameSection(conversation.id) ? (event) => { event.preventDefault(); event.stopPropagation(); dropInSection(conversation.id); } : undefined}
      onDragEnd={() => setDragging(null)}>
      <button type="button" data-chat-row={conversation.id} className={`bc-chat-conversation ${selectedId === conversation.id ? "is-selected" : ""} ${conversation.unread ? "is-unread" : ""}`} onClick={() => { onSelect?.(conversation.id); setMobileThread(true); }} aria-current={selectedId === conversation.id ? "true" : undefined}
        onKeyDown={conversation.pinned && onMovePinned ? (event) => {
          // "Move the selected chat or channel up/down in the list." Ctrl+Alt+Shift+↑/↓ (T-412; Microsoft Support "Keyboard shortcuts for
          // Microsoft Teams", read 2026-12-14): a pinned chat, as "Move up/down" in its menu; the focus stays on it.
          if (!event.ctrlKey || !event.altKey || !event.shiftKey || (event.key !== "ArrowUp" && event.key !== "ArrowDown")) return;
          const direction = event.key === "ArrowUp" ? -1 : 1;
          const at = pinnedIds.indexOf(conversation.id);
          event.preventDefault();
          if (at + direction < 0 || at + direction >= pinnedIds.length) return;
          const id = conversation.id;
          void Promise.resolve(onMovePinned(id, direction)).then(() => root.current?.querySelector<HTMLElement>(`[data-conversation="${id}"]`)?.focus());
        } : undefined} data-conversation={conversation.id}>
        <span className="bc-presence-anchor"><ChatAvatar conversationId={conversation.id} imageVersion={conversation.imageVersion} muted={conversation.muted} {...avatarOf(conversation)} />{conversation.presenceUserId && <PresenceDot userId={conversation.presenceUserId} />}</span><span className="bc-chat-conversation-copy"><strong>{conversation.title}</strong>{conversation.lastAt && <time className="bc-chat-list-time" dateTime={conversation.lastAt}>{formatListTime(new Date(conversation.lastAt), i18n.language, timeSettings)}</time>}{conversation.subtitle && <span>{conversation.subtitle}</span>}</span>
        {conversation.unread && !conversation.mentioned && <span className="bc-chat-unread-mark" role="img" aria-label={t("chat.filter.unread")} />}
        {conversation.mentioned && <span className="bc-chat-mention-mark" role="img" aria-label={t("chat.mentionedMark")}>@</span>}
        {conversation.muted && <MutedOutlined className="bc-chat-muted" aria-label={t("chat.mutedMark")} />}
      </button>
      {onListAction && <>
        <button type="button" className="bc-chat-more" aria-label={t("chat.moreOptions", { title: conversation.title })} aria-haspopup="menu" aria-expanded={menuFor === conversation.id} onClick={() => setMenuFor((open) => open === conversation.id ? null : conversation.id)}><MoreOutlined aria-hidden="true" /></button>
        {leaving?.id === conversation.id && <div ref={intoView} className="bc-chat-menu bc-chat-leave" role="dialog" aria-label={t("chat.leaveTitle", { title: leaving.title })}>
          <p>{t("chat.leaveText")}</p>
          <label><input type="checkbox" checked={leaving.removeHistory} disabled={!deleteChat}
            onChange={(event) => setLeaving({ ...leaving, removeHistory: event.target.checked })} /> {t("chat.leaveRemoveHistory")}</label>
          <button type="button" className="bc-primary" onClick={() => { const { id, removeHistory } = leaving; setLeaving(null);
            void onListAction?.(id, removeHistory ? "leaveRemoveHistory" : "leave"); }}>{t("chat.leaveConfirmButton")}</button>
          <button type="button" onClick={() => setLeaving(null)}>{t("chat.cancel")}</button>
        </div>}
        {menuFor === conversation.id && <div ref={intoView} className="bc-chat-menu" role="menu">
          <button type="button" role="menuitem" onClick={() => act(conversation.id, conversation.pinned ? "unpin" : "pin")}><PushpinOutlined aria-hidden="true" /> {t(conversation.pinned ? "chat.unpin" : "chat.pin")}</button>
          {conversation.pinned && onMovePinned && pinnedIds.indexOf(conversation.id) > 0 &&
            <button type="button" role="menuitem" onClick={() => { setMenuFor(null); void onMovePinned(conversation.id, -1); }}>{t("chat.pinUp")}</button>}
          {conversation.pinned && onMovePinned && pinnedIds.indexOf(conversation.id) < pinnedIds.length - 1 &&
            <button type="button" role="menuitem" onClick={() => { setMenuFor(null); void onMovePinned(conversation.id, 1); }}>{t("chat.pinDown")}</button>}
          <button type="button" role="menuitem" onClick={() => act(conversation.id, conversation.muted ? "unmute" : "mute")}>{t(conversation.muted ? "chat.unmute" : "chat.mute")}</button>
          <button type="button" role="menuitem" onClick={() => act(conversation.id, "markUnread")}>{t("chat.markUnread")}</button>
          <button type="button" role="menuitem" onClick={() => act(conversation.id, "hide")}>{t("chat.hide")}</button>
          {conversation.direct && deleteChat && <button type="button" role="menuitem" onClick={() => act(conversation.id, "removeHistory")}>{t("chat.removeHistory")}</button>}
          {(conversation.blockable || conversation.externalRequest === "blocked") && <button type="button" role="menuitem"
            onClick={() => act(conversation.id, conversation.externalRequest === "blocked" ? "unblock" : "block")}>
            {t(conversation.externalRequest === "blocked" ? "chat.externalRequest.unblock" : "chat.externalRequest.block")}</button>}
          {(conversation.meeting || conversation.group) && !conversation.readOnlyNotice && <button type="button" role="menuitem"
            onClick={() => { setMenuFor(null); setLeaving({ id: conversation.id, title: conversation.title, removeHistory: false }); }}>
            {t(conversation.meeting ? "chat.leaveMeetingChat" : "chat.leaveChat")}</button>}
          {onWorkflows && <button type="button" role="menuitem" onClick={() => { setMenuFor(null); onWorkflows(conversation.id); }}>{t("workflows.open")}</button>}
          {onWebhooks && <button type="button" role="menuitem" onClick={() => { setMenuFor(null); onWebhooks(conversation.id); }}>{t("webhooks.open")}</button>}
          {onBots && conversation.group && <button type="button" role="menuitem" onClick={() => { setMenuFor(null); onBots(conversation.id); }}>{t("bots.openInChat")}</button>}
          {onSectionAction && <>
            {sections.filter((section) => section.id !== sectionOf.get(conversation.id)).map((section) => (
              <button key={section.id} type="button" role="menuitem" onClick={() => sectionAct({ type: "assign", conversationId: conversation.id, sectionId: section.id })}>
                {t("chat.sections.moveTo", { name: section.name })}</button>
            ))}
            {sectionOf.has(conversation.id) && <button type="button" role="menuitem" onClick={() => sectionAct({ type: "assign", conversationId: conversation.id, sectionId: null })}>{t("chat.sections.removeFrom")}</button>}
            {sectionOf.has(conversation.id) && (() => {
              // Same as dragging inside the section, for keyboard and screen reader users.
              const sectionId = sectionOf.get(conversation.id)!;
              const ids = sections.find((section) => section.id === sectionId)?.conversationIds ?? [];
              const at = ids.indexOf(conversation.id);
              const swap = (to: number) => { const next = [...ids]; [next[at], next[to]] = [next[to]!, next[at]!]; sectionAct({ type: "order", sectionId, conversationIds: next }); };
              return <>
                {at > 0 && <button type="button" role="menuitem" onClick={() => swap(at - 1)}>{t("chat.pinUp")}</button>}
                {at >= 0 && at < ids.length - 1 && <button type="button" role="menuitem" onClick={() => swap(at + 1)}>{t("chat.pinDown")}</button>}
              </>;
            })()}
            <button type="button" role="menuitem" onClick={() => sectionAct({ type: "create", conversationId: conversation.id })}>{t("chat.sections.newWith")}</button>
          </>}
        </div>}
      </>}
    </div>
  );

  useEffect(() => {
    if (selectedId) setMobileThread(true);
  }, [selectedId]);
  const backToList = () => {
    const left = selectedId;
    setMobileThread(false);
    onBack?.();
    // Where the person was in the list, for the keyboard and the eye.
    window.setTimeout(() => { if (left) root.current?.querySelector<HTMLElement>(`[data-chat-row="${CSS.escape(left)}"]`)?.focus(); }, 0);
  };

  useLayoutEffect(() => {
    const body = threadBody.current;
    const changedConversation = previousSelection.current !== selectedId;
    previousSelection.current = selectedId;
    const newest = messages.at(-1);
    // One's own new message is shown even when it was written while reading older ones (BUG-316).
    const justSent = !changedConversation && newest?.own === true && newest.id !== newestSeen.current && newestSeen.current !== undefined;
    newestSeen.current = newest?.id;
    // A message jumped to is shown once; after that the view follows the newest one again as usual.
    const jumping = Boolean(focusMessageId) && focused.current !== focusMessageId;
    if (body && (justSent || (!jumping && (changedConversation || nearBottom.current)))) body.scrollTop = body.scrollHeight;
    if (changedConversation || justSent) { nearBottom.current = true; setAway(false); }
  }, [selectedId, messages, focusMessageId]);

  // The same message can be gone back to again: its place is shown at once when it is loaded.
  const jumpTo = (sequence: number, id: string) => {
    if (id === focusMessageId) {
      nearBottom.current = false;
      document.getElementById(`bc-msg-${id}`)?.scrollIntoView?.({ block: "center" });
    }
    onJumpTo?.(sequence, id);
  };

  // Pictures, cards and polls grow after they arrive, and the message box below grows and shrinks: someone reading the newest message
  // stays on it (BUG-160, BUG-172).
  const empty = messages.length === 0;
  useEffect(() => {
    const body = threadBody.current;
    const list = body?.querySelector(".bc-chat-messages");
    if (!body || !list || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(() => { if (nearBottom.current) body.scrollTop = body.scrollHeight; });
    observer.observe(list);
    observer.observe(body);
    return () => observer.disconnect();
  }, [selectedId, empty]);

  // A jumped-to message is brought into view and briefly highlighted.
  useEffect(() => {
    if (!focusMessageId) focused.current = null;
    // Once: a new message or receipt later must not pull the reader back to it.
    if (!focusMessageId || focused.current === focusMessageId) return;
    const element = document.getElementById(`bc-msg-${focusMessageId}`);
    if (!element) return;
    focused.current = focusMessageId;
    nearBottom.current = false;
    element.scrollIntoView?.({ block: "center" });
    element.classList.add("is-focused");
    window.setTimeout(() => element.classList.remove("is-focused"), 2_000);
  }, [focusMessageId, messages]);

  // Ctrl/Cmd+F searches the open chat instead of the page.
  useEffect(() => {
    if (!onSearchChange || !selected) return;
    const onKey = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "f") {
        event.preventDefault();
        onSearchChange(search?.query ?? "");
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onSearchChange, search?.query, selected]);

  // Alt+Shift+A calls the open chat, Alt+Shift+V with video (T-390; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read
  // 2026-12-14: "Start audio call." Alt+Shift+A, "Start video call." Alt+Shift+V).
  const calling = Boolean(onCall && selected);
  useEffect(() => {
    if (!calling || !onCall) return;
    const onKey = (event: KeyboardEvent) => {
      if (!event.altKey || !event.shiftKey || event.ctrlKey || event.metaKey) return;
      if (event.code === "KeyA") onCall(false);
      else if (event.code === "KeyV") onCall(true);
      else return;
      event.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [calling, onCall]);

  // Moving between the parts of the chat (T-402; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14):
  // "Move focus to chat or channel list." Ctrl+L, "Move focus to message pane." Ctrl+M, "Go to compose box." Ctrl+R and
  // "Jump to last read or newest message." Ctrl+J. Ctrl+R and Ctrl+L would otherwise reload the page or reach the address bar.
  // Also "Reply to the last message." Alt+Shift+R and "React to the last message." Ctrl+Alt+R (T-403).
  const root = useRef<HTMLDivElement>(null);
  // The chat list's width (T-417; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Move focus to pane
  // divider." Ctrl+Alt+Enter, "Return pane to the default width." Ctrl+Shift+Enter): dragged or moved with the arrows on the divider,
  // kept on this device, in rem; none means the default.
  const [listWidth, setListWidth] = usePaneWidth(LIST_WIDTH_KEY);
  const divider = useRef<HTMLDivElement>(null);
  const widthKeys = useRef({ reset: () => setListWidth(null) });
  widthKeys.current = { reset: () => setListWidth(null) };
  const newChat = useRef(onNewChat);
  newChat.current = onNewChat;
  const showMembers = useRef(onShowMembers);
  showMembers.current = onToggleDetails ?? (selected?.group ? onShowMembers : undefined);
  const popOut = useRef(onPopOut);
  popOut.current = selected ? onPopOut : undefined;
  // "Jump to last read or newest message." Ctrl+J (T-426): the first message unread at opening, loaded or to be loaded.
  const lastRead = useRef({ id: firstUnreadId, jump: unreadJump });
  lastRead.current = { id: firstUnreadId, jump: unreadJump };
  const hasChannels = useRef(false);
  hasChannels.current = Boolean(channelsSection);
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const here = root.current;
      if (!here || event.metaKey) return;
      const newest = () => {
        const items = here.querySelectorAll<HTMLElement>(".bc-chat-thread-body .bc-chat-message");
        return items[items.length - 1] ?? null;
      };
      const lastAction = (action: string) => {
        const items = [...here.querySelectorAll<HTMLElement>(".bc-chat-thread-body .bc-chat-message")].reverse();
        return items.map((item) => item.querySelector<HTMLElement>(`[data-action="${action}"]`)).find(Boolean) ?? null;
      };
      if (event.code === "KeyR" && event.altKey && (event.shiftKey !== event.ctrlKey)) {
        const button = lastAction(event.shiftKey ? "reply" : "react");
        if (!button) return;
        event.preventDefault();
        button.closest<HTMLElement>(".bc-chat-message")?.focus();
        if (event.shiftKey || button.getAttribute("aria-expanded") !== "true") button.click();
        return;
      }
      if (event.key === "Enter" && !event.defaultPrevented && event.ctrlKey && (event.altKey !== event.shiftKey)) {
        // Ctrl+Alt+Enter: the divider; Ctrl+Shift+Enter: the default width (the message box sends with it first, as with Ctrl+Enter).
        event.preventDefault();
        if (event.altKey) divider.current?.focus();
        else widthKeys.current.reset();
        return;
      }
      // "See all unread chats." Ctrl+Alt+U, "See all chat conversations." Ctrl+Alt+C, "See all channel conversations." Ctrl+Alt+A,
      // "See all meeting chats." Ctrl+Alt+B, "Clear all filters." Ctrl+Alt+Z (T-404).
      if (event.ctrlKey && event.altKey && !event.shiftKey) {
        const views: Record<string, ListFilter> = { KeyU: "unread", KeyC: "chats", KeyB: "meetings", KeyZ: "all", ...(hasChannels.current ? { KeyA: "channels" as const } : {}) };
        const next = views[event.code];
        if (!next) return;
        event.preventDefault();
        setListFilter(next);
        return;
      }
      // "Start a new chat." Ctrl+N (T-406). A browser keeps Ctrl+N for a new window, so Alt+N does the same there (BlueChat's own).
      if (event.code === "KeyN" && !event.shiftKey && (event.ctrlKey !== event.altKey) && newChat.current) {
        event.preventDefault();
        newChat.current();
        return;
      }
      if (event.code === "KeyQ" && event.altKey && !event.ctrlKey && !event.shiftKey) {
        event.preventDefault();
        foldAll.current();
        return;
      }
      // "Open filter." Ctrl+Shift+F: the box that filters the chat list; "Toggle details pane." Alt+P: a group chat's people (T-414).
      if (event.code === "KeyF" && event.ctrlKey && event.shiftKey && !event.altKey) {
        const box = here.querySelector<HTMLInputElement>(".bc-chat-list .bc-chat-search input");
        if (!box) return;
        event.preventDefault();
        box.focus();
        box.select();
        return;
      }
      if (event.code === "KeyP" && event.altKey && !event.ctrlKey && !event.shiftKey && showMembers.current) {
        event.preventDefault();
        showMembers.current();
        return;
      }
      // "Open existing conversation in new window." Ctrl+O (T-411): the open chat, as its pop-out button.
      if (event.code === "KeyO" && event.ctrlKey && !event.altKey && !event.shiftKey && popOut.current) {
        event.preventDefault();
        popOut.current();
        return;
      }
      // "Open 1st … 9th tab on chat header." Alt+1 … Alt+9 (T-405).
      if (event.altKey && !event.ctrlKey && !event.shiftKey && /^Digit[1-9]$/.test(event.code)) {
        const tab = here.querySelectorAll<HTMLElement>(".bc-chat-tabs [role=tab]")[Number(event.code.slice(5)) - 1];
        if (!tab) return;
        event.preventDefault();
        tab.click();
        tab.focus();
        return;
      }
      if (!event.ctrlKey || event.altKey || event.shiftKey) return;
      let target: HTMLElement | null = null;
      if (event.code === "KeyL") target = here.querySelector<HTMLElement>(".bc-chat-conversation.is-selected") ?? here.querySelector<HTMLElement>(".bc-chat-conversation");
      else if (event.code === "KeyM") target = here.querySelector<HTMLElement>(".bc-chat-thread-body .bc-chat-message:focus-within") ?? newest();
      else if (event.code === "KeyR") target = here.querySelector<HTMLElement>(".bc-chat-thread [contenteditable=\"true\"]");
      else if (event.code === "KeyJ") {
        const unread = lastRead.current.id ? here.querySelector<HTMLElement>(`#bc-msg-${CSS.escape(lastRead.current.id)} .bc-chat-message`) : null;
        if (unread) {
          event.preventDefault();
          unread.scrollIntoView?.({ block: "center" });
          unread.focus();
          return;
        }
        if (lastRead.current.jump) {
          event.preventDefault();
          lastRead.current.jump();
          return;
        }
        target = newest();
        if (threadBody.current) threadBody.current.scrollTop = threadBody.current.scrollHeight;
      } else return;
      if (!target) return;
      event.preventDefault();
      target.focus();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  return (
    <div ref={root} className={`bc-chat ${newChatPane || (mobileThread && (selected || mainOverride)) ? "bc-chat-thread-open" : ""}`}
      style={listWidth === null ? undefined : { ["--bc-chat-list-width" as string]: `${listWidth}rem` }}>
      <aside className="bc-chat-list" aria-label={t("chat.listLabel")} onKeyDown={onMarkAllRead ? (event) => {
        const typing = event.target instanceof HTMLElement && (event.target.matches("input, textarea, select") || event.target.isContentEditable);
        // Shift+Enter (T-319) or "Mark all as read." Shift+Escape (T-408; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14).
        if ((event.key === "Enter" || event.key === "Escape") && event.shiftKey && !event.ctrlKey && !event.altKey && !event.metaKey && !typing) { event.preventDefault(); onMarkAllRead(); }
      } : undefined}>
        <span className="bc-chat-eyebrow">{t("chat.workspace")}</span>
        <div className="bc-chat-list-title"><h1>{t("nav.chat")}</h1>
          {onMarkAllRead && <button type="button" className="bc-chat-more" aria-label={t("chat.markAllRead")} title={t("chat.markAllReadHint")} aria-keyshortcuts="Shift+Enter Shift+Escape"
            onClick={onMarkAllRead}><CheckOutlined aria-hidden="true" /></button>}
          {onNewChat && <button type="button" className="bc-chat-more" aria-label={t("people.newChat")} title="Ctrl+N / Alt+N" onClick={onNewChat}><EditOutlined aria-hidden="true" /></button>}</div>
        {quickViews?.section}
        {!quickViews && onToggleSaved && <button type="button" className="bc-chat-filter bc-chat-saved-toggle" aria-pressed={Boolean(saved)} onClick={onToggleSaved}>{t("chat.saved")}</button>}
        {!quickViews && reminders && <button type="button" className="bc-chat-filter bc-chat-saved-toggle" aria-pressed={reminders.open} onClick={reminders.onToggle}>
          {t("reminders.title")}{reminders.due > 0 && <span className="bc-reminder-badge" aria-label={t("reminders.dueCount", { count: reminders.due })}>{reminders.due}</span>}</button>}
        {!unavailable && <label className="bc-chat-search"><SearchOutlined aria-hidden="true" /><span className="bc-chat-sr">{t("chat.search")}</span><input value={filter} onChange={(event) => setFilter(event.target.value)} placeholder={t("chat.search")} /></label>}
        {quickViews?.panel ? quickViews.panel : reminders?.open ? reminders.panel : saved ? <div className="bc-chat-saved" aria-label={t("chat.saved")}>
          {onSavedWhereChange && <div className="bc-chat-filters" role="radiogroup" aria-label={t("chat.savedWhere")}>
            {(["All", "Chats", "Channels"] as const).map((where) => <button key={where} type="button" role="radio" aria-checked={savedWhere === where}
              className="bc-chat-filter" onClick={() => onSavedWhereChange(where)}>{t(`chat.savedWhere${where}`)}</button>)}
          </div>}
          {saved.length === 0 ? <p className="bc-chat-status">{t("chat.savedEmpty")}</p> : saved.map((item) => (
            <div className="bc-chat-saved-item" key={item.id}>
              <button type="button" className="bc-chat-conversation" onClick={() => { if (item.open) { item.open(); return; } onSelect?.(item.conversationId); setMobileThread(true); }}>
                <span className="bc-chat-conversation-copy"><strong>{item.conversationTitle}</strong><span>{item.author}: {item.deleted ? t("chat.savedDeleted") : item.text}</span></span>
              </button>
              {(item.unsave || onUnsave) && <button type="button" className="bc-chat-action"
                onClick={() => void (item.unsave ? item.unsave() : onUnsave?.(item.conversationId, item.id))}>{t("chat.unsave")}</button>}
            </div>
          ))}
          {hasMoreSaved && onLoadMoreSaved && <button type="button" className="bc-chat-action" onClick={onLoadMoreSaved}>{t("chat.savedMore")}</button>}
        </div> : unavailable ? <p className="bc-chat-status">{t("chat.unavailable")}</p> : <>
          <div className="bc-chat-filters" role="group" aria-label={t("chat.filterLabel")}>
            {/* With chats and channels together (D66), "Channels" shows only the teams and channels (T-015). */}
            {[...FILTERS, ...(channelsSection ? ["channels" as const] : [])].map((value) => <button key={value} type="button" className="bc-chat-filter" aria-pressed={listFilter === value} onClick={() => setListFilter(value)}>{t(`chat.filter.${value}`)}</button>)}
            {onSectionAction && !loading && listFilter !== "channels" && <button type="button" className="bc-chat-filter" aria-label={t("chat.sections.new")} title={t("chat.sections.new")}
              onClick={() => sectionAct({ type: "create" })}><PlusOutlined aria-hidden="true" /></button>}
          </div>
          {hiddenMatches.length > 0 && <div className="bc-chat-custom-section" role="group" aria-label={t("chat.hiddenChats")}>
            <div className="bc-chat-section-label">{t("chat.hiddenChats")}</div>
            {hiddenMatches.map((chat) => <div className="bc-chat-saved-item" key={chat.id}>
              <span className="bc-chat-conversation-copy"><strong>{chat.title}</strong></span>
              <button type="button" className="bc-chat-action" aria-label={t("chat.unhideChat", { title: chat.title })} onClick={() => void onUnhide!(chat.id)}>{t("chat.unhide")}</button>
            </div>)}
          </div>}
          {listFilter === "channels" ? null : loading ? <p className="bc-chat-status">{t("app.loading")}</p> : visible.length === 0 && hiddenMatches.length === 0 ? <p className="bc-chat-status">{query || listFilter !== "all" ? t("chat.noResults") : t("empty.chat.title")}</p> : <>
            {pinned.length > 0 && <><div className="bc-chat-section-label">{t("chat.pinned")}</div>{pinned.map(item)}</>}
            {sections.map((section, index) => {
              const onlyUnread = unreadOnly.has(section.id);
              const readChats = onlyUnread ? section.conversationIds.flatMap((id) => {
                const chat = byId.get(id);
                return chat && !chat.pinned && !chat.unread ? [chat] : [];
              }) : [];
              const entries = section.conversationIds.flatMap((id) => {
                const chat = byId.get(id);
                if (chat) return chat.pinned || (onlyUnread && !chat.unread) ? [] : [item(chat)];
                const channel = !query && listFilter === "all" ? sectionChannel?.(id) : null;
                return channel ? [<Fragment key={id}>{channel}</Fragment>] : [];
              });
              return <div key={section.id} className="bc-chat-custom-section" role="group" aria-label={section.name} {...dropTarget(section.id)} {...channelDrop(section.id)}>
                <div className="bc-chat-section-label bc-chat-section-head" draggable={Boolean(onSectionAction)}
                  onDragStart={onSectionAction ? (event) => { event.stopPropagation(); event.dataTransfer.effectAllowed = "move"; event.dataTransfer.setData("text/plain", section.name); setDraggingSection(section.id); } : undefined}
                  onDragOver={draggingSection && draggingSection !== section.id ? (event) => event.preventDefault() : undefined}
                  onDrop={draggingSection ? (event) => { event.preventDefault(); event.stopPropagation(); dropSectionOn(section.id); } : undefined}
                  onDragEnd={() => setDraggingSection(null)}>
                  <button type="button" className="bc-chat-fold" aria-expanded={!folded.has(section.id)} aria-label={t(folded.has(section.id) ? "chat.sections.unfold" : "chat.sections.fold", { name: section.name })}
                    title="Alt+Q" onClick={() => toggleFolded(section.id)}>{folded.has(section.id) ? <RightOutlined aria-hidden="true" /> : <DownOutlined aria-hidden="true" />}</button>
                  <span>{section.name}</span>
                  {onlyUnread && <button type="button" className="bc-chat-more" aria-pressed={readListOf === section.id}
                    aria-label={t("chat.sections.seeRead", { name: section.name })} title={t("chat.sections.seeRead", { name: section.name })}
                    onClick={() => setReadListOf((open) => open === section.id ? null : section.id)}><EyeOutlined aria-hidden="true" /></button>}
                  {onSectionAction && <button type="button" className="bc-chat-more" aria-label={t("chat.sections.options", { name: section.name })} aria-haspopup="menu" aria-expanded={sectionMenu === section.id}
                    onClick={() => setSectionMenu((open) => open === section.id ? null : section.id)}><MoreOutlined aria-hidden="true" /></button>}
                </div>
                {sectionMenu === section.id && <div ref={intoView} className="bc-chat-menu" role="menu">
                  <button type="button" role="menuitem" onClick={() => sectionAct({ type: "rename", id: section.id })}>{t("chat.sections.rename")}</button>
                  {index > 0 && <button type="button" role="menuitem" onClick={() => sectionAct({ type: "move", id: section.id, direction: -1 })}>{t("chat.sections.up")}</button>}
                  {index < sections.length - 1 && <button type="button" role="menuitem" onClick={() => sectionAct({ type: "move", id: section.id, direction: 1 })}>{t("chat.sections.down")}</button>}
                  <button type="button" role="menuitemcheckbox" aria-checked={onlyUnread}
                    onClick={() => { setSectionMenu(null); setReadListOf(null); toggleUnreadOnly(section.id); }}>{t("chat.sections.unreadOnly")}</button>
                  <button type="button" role="menuitem" onClick={() => sectionAct({ type: "delete", id: section.id })}>{t("chat.sections.delete")}</button>
                </div>}
                {readListOf === section.id && onlyUnread && <div className="bc-chat-read-list" role="group" aria-label={t("chat.sections.readList", { name: section.name })}>
                  {readChats.length === 0 ? <p className="bc-chat-status">{t("chat.sections.noneRead")}</p> : readChats.map(item)}
                </div>}
                {folded.has(section.id) ? null : entries.length === 0
                  ? <p className="bc-chat-status">{t(onlyUnread ? "chat.sections.allRead" : "chat.sections.empty")}</p> : entries}
              </div>;
            })}
            {(others.length > 0 || draggingChat) && <div className="bc-chat-plain-list" {...dropTarget(null)}><div className="bc-chat-section-label">{t("chat.conversations")}</div>{others.map(item)}</div>}
            {(mutedFirst ? ["muted", "meetings"] as const : ["meetings", "muted"] as const).map((kind) => {
              const list = kind === "muted" ? mutedOthers : meetingOthers;
              const label = t(kind === "muted" ? "chat.mutedSection" : "chat.meetingSection");
              return list.length > 0 && <div key={kind} className="bc-chat-plain-list" role="group" aria-label={label}>
                <div className="bc-chat-section-label">{label}</div>{list.map(item)}</div>;
            })}
          </>}
          {!loading && (listFilter === "all" || listFilter === "channels") && channelsSection}
          {!loading && !query && listFilter === "all" && firstUse}
        </>}
      </aside>
      <PaneDivider ref={divider} className="bc-chat-divider" label={t("chat.listWidth")} width={listWidth} onWidth={setListWidth}
        pane={() => root.current?.querySelector<HTMLElement>(".bc-chat-list")} />
      <section className="bc-chat-thread" aria-label={mainOverride ? t("shell.content") : selected?.title ?? t("shell.content")}>
        {newChatPane ? newChatPane : mainOverride ? <>
          <header className="bc-chat-thread-header bc-chat-override-back"><button type="button" className="bc-chat-back" aria-label={t("chat.back")} onClick={() => setMobileThread(false)}><ArrowLeftOutlined aria-hidden="true" /></button></header>
          {mainOverride}
        </> : selected ? <>
          <header className={`bc-chat-thread-header${headerMore ? " is-more" : ""}`}><button type="button" className="bc-chat-back" aria-label={t("chat.back")} onClick={backToList}><ArrowLeftOutlined aria-hidden="true" /></button><ChatAvatar conversationId={selected.id} imageVersion={selected.imageVersion} {...avatarOf(selected)} /><div className="bc-chat-thread-title"><h2>{selected.title}</h2></div>
            {onPopOut && <button type="button" className="bc-chat-more bc-narrow-extra" aria-label={t("chat.popOut")} title="Ctrl+O" onClick={onPopOut}><ExportOutlined aria-hidden="true" /></button>}
            {onCall && <button type="button" className="bc-chat-more" aria-label={t("call.video")} title="Alt+Shift+V" onClick={() => onCall(true)}><VideoCameraOutlined aria-hidden="true" /></button>}
            {onCall && <button type="button" className="bc-chat-more" aria-label={t("call.audio")} title="Alt+Shift+A" onClick={() => onCall(false)}><PhoneOutlined aria-hidden="true" /></button>}
            {onShareScreen && canPickScreen() && <button type="button" className="bc-chat-more bc-narrow-extra" aria-label={t("chat.shareScreen")} onClick={onShareScreen}><DesktopOutlined aria-hidden="true" /></button>}
            {onShowFiles && !onTabChange && <button type="button" className="bc-chat-more bc-narrow-extra" aria-label={t("files.tab")} onClick={onShowFiles}><FolderOutlined aria-hidden="true" /></button>}
            {selected.group && onShowMembers && <button type="button" className="bc-chat-more bc-narrow-extra" aria-label={t("people.members")} title="Alt+P" onClick={onShowMembers}><TeamOutlined aria-hidden="true" /></button>}
            {onToggleNotes && <button type="button" className="bc-chat-more bc-narrow-extra" aria-pressed={notesOpen === true}
              aria-label={t(notesOpen ? "chatNotes.close" : "chatNotes.open")} title={t(notesOpen ? "chatNotes.close" : "chatNotes.open")} onClick={onToggleNotes}><FormOutlined aria-hidden="true" /></button>}
            {onToggleDetails && <button type="button" className="bc-chat-more bc-narrow-extra" aria-pressed={detailsOpen === true} title="Alt+P"
              aria-label={t(detailsOpen ? "chat.details.close" : "chat.details.open")} onClick={onToggleDetails}><InfoCircleOutlined aria-hidden="true" /></button>}
            {onSearchChange && <button type="button" className="bc-chat-more bc-narrow-extra" aria-label={t("chat.searchInChat")} aria-pressed={Boolean(search)} onClick={() => onSearchChange(search ? null : "")}><SearchOutlined aria-hidden="true" /></button>}
            {/* A phone shows the calls and puts the rest behind this (T-922). */}
            <button type="button" className="bc-chat-more bc-narrow-more" aria-label={t("chat.headerMore")} aria-expanded={headerMore} onClick={() => setHeaderMore((open) => !open)}><MoreOutlined aria-hidden="true" /></button></header>
          {onTabChange && <div className="bc-chat-tabs" role="tablist" aria-label={t("chat.tabs")}>
            {CHAT_TABS.map((value) => <button key={value} type="button" role="tab" id={`bc-tab-${value}`} aria-selected={tab === value}
              aria-controls={`bc-tabpanel-${value}`} tabIndex={tab === value ? 0 : -1} onClick={() => onTabChange(value)}
              onKeyDown={(event) => {
                // Arrow keys move between tabs, as for any tab list.
                const step = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
                if (!step) return;
                const next = CHAT_TABS[(CHAT_TABS.indexOf(value) + step + CHAT_TABS.length) % CHAT_TABS.length] as ChatTab;
                onTabChange(next);
                document.getElementById(`bc-tab-${next}`)?.focus();
              }}>{t(`chat.tab.${value}`)}</button>)}
            {tabsExtra}
          </div>}
          {threadPanel}
          {/* Urgent messages from any chat are announced whichever tab is open. */}
          {urgentAlert && <div className="bc-chat-urgent" role="alert"><span>{urgentAlert.text}</span><button type="button" className="bc-chat-action" onClick={() => onSelect?.(urgentAlert.conversationId)}>{t("chat.open")}</button></div>}
          {tab !== "chat" && <div className="bc-chat-tabpanel" role="tabpanel" id={`bc-tabpanel-${tab}`} aria-labelledby={`bc-tab-${tab}`}>{tabContent}</div>}
          {/* The conversation stays mounted under the other tabs, so unsaved typing in the composer survives a tab switch. */}
          <div className="bc-chat-tabbody" hidden={tab !== "chat"} {...(onTabChange ? { role: "tabpanel", id: "bc-tabpanel-chat", "aria-labelledby": "bc-tab-chat" } : {})}>
          {search && <div className="bc-chat-search-panel" role="search">
            <div className="bc-chat-search-row">
              <input autoFocus aria-label={t("chat.searchInChat")} placeholder={t("chat.searchPlaceholder")} value={search.query} onChange={(event) => onSearchChange?.(event.target.value)}
                onKeyDown={(event) => { if (event.key === "Escape") onSearchChange?.(null); }} />
              {onSearchFilesChange && <button type="button" className="bc-chat-search-filter" aria-pressed={Boolean(search.hasAttachment)}
                onClick={() => onSearchFilesChange(!search.hasAttachment)}><PaperClipOutlined aria-hidden="true" />{t("chat.searchWithFiles")}</button>}
              <button type="button" className="bc-chat-more" aria-label={t("chat.searchClose")} onClick={() => onSearchChange?.(null)}><CloseOutlined aria-hidden="true" /></button>
            </div>
            {onSearchFiltersChange && <div className="bc-chat-search-row bc-chat-search-filters" role="group" aria-label={t("chat.searchFilters")}>
              <select aria-label={t("chat.searchSender")} value={searchFilters.senderId ?? ""}
                onChange={(event) => onSearchFiltersChange({ ...searchFilters, senderId: event.target.value || undefined })}>
                <option value="">{t("chat.searchAnySender")}</option>
                {searchPeople.map((person) => <option key={person.id} value={person.id}>{person.name}</option>)}
              </select>
              <select aria-label={t("chat.searchFileType")} value={searchFilters.fileType ?? ""}
                onChange={(event) => onSearchFiltersChange({ ...searchFilters, fileType: event.target.value || undefined })}>
                <option value="">{t("chat.searchAnyFile")}</option>
                {SEARCH_FILE_TYPES.map((type) => <option key={type} value={type}>{t(`chat.searchFileTypes.${type}`)}</option>)}
              </select>
              <label>{t("chat.searchFrom")}<input type="date" value={searchFilters.from ?? ""} max={searchFilters.to}
                onChange={(event) => onSearchFiltersChange({ ...searchFilters, from: event.target.value || undefined })} /></label>
              <label>{t("chat.searchTo")}<input type="date" value={searchFilters.to ?? ""} min={searchFilters.from}
                onChange={(event) => onSearchFiltersChange({ ...searchFilters, to: event.target.value || undefined })} /></label>
              {hasFilters(searchFilters) && <button type="button" className="bc-chat-action" onClick={() => onSearchFiltersChange({})}>{t("chat.searchClearFilters")}</button>}
            </div>}
            {searchTooShort({ ...search, filters: searchFilters }) ? <p className="bc-chat-status">{t(search.hasAttachment ? "chat.searchHintFiles" : "chat.searchHint")}</p>
              : search.loading ? <p className="bc-chat-status">{t("app.loading")}</p>
              : search.results.length === 0 ? <p className="bc-chat-status">{t("chat.searchNone")}</p>
              : <ul className="bc-chat-search-results">{search.results.map((result) => <li key={result.id}>
                <button type="button" onClick={() => jumpTo(result.sequence, result.id)}>
                  <span className="bc-chat-search-meta"><strong>{result.author}</strong> <time>{result.when}</time></span>
                  <span className="bc-chat-search-text">{highlightMatches(result.text || (result.files ?? []).join(", "), search.query).map((piece, index) =>
                    piece.match ? <mark key={index}>{piece.text}</mark> : <span key={index}>{piece.text}</span>)}</span>
                  {result.text && result.files && result.files.length > 0 && <span className="bc-chat-search-files"><PaperClipOutlined aria-hidden="true" />
                    {highlightMatches(result.files.join(", "), search.query).map((piece, index) => piece.match ? <mark key={index}>{piece.text}</mark> : <span key={index}>{piece.text}</span>)}</span>}
                </button>
              </li>)}</ul>}
          </div>}
          {unreadJump && <button type="button" className="bc-chat-jump" onClick={unreadJump}>{t("chat.jumpUnread")}</button>}
          {copyOff && <p className="bc-chat-nocopy-note" role="note">{t("chat.copyOff")}</p>}
          {pinnedMessage && <div className="bc-chat-pinned" role="status"><PushpinOutlined aria-hidden="true" />{onJumpTo && pinnedMessage.sequence !== undefined && pinnedMessage.id
            ? <button type="button" className="bc-chat-pinned-link" aria-label={t("chat.goToPinned")} onClick={() => jumpTo(pinnedMessage.sequence!, pinnedMessage.id!)}><strong>{pinnedMessage.author}</strong> {pinnedMessage.text}</button>
            : <span><strong>{pinnedMessage.author}</strong> {pinnedMessage.text}</span>}{onUnpin && !readOnly && <button type="button" className="bc-chat-action" onClick={() => void onUnpin()}>{t("chat.unpinMessage")}</button>}</div>}
          <div className={`bc-chat-thread-body${copyOff ? " bc-chat-nocopy" : ""}`} ref={threadBody}
            onCopy={copyOff ? (event) => event.preventDefault() : undefined} onCut={copyOff ? (event) => event.preventDefault() : undefined} onScroll={(event) => {
              const body = event.currentTarget;
              // Only going up leaves the newest message: content that grew before this event arrived does not (BUG-160).
              if (body.scrollHeight - body.scrollTop - body.clientHeight < 80) nearBottom.current = true;
              else if (body.scrollTop < lastTop.current) nearBottom.current = false;
              lastTop.current = body.scrollTop;
              setAway(!nearBottom.current);
            }} aria-live="polite">
            {messages.length === 0 && loadingMessages ? <p className="bc-chat-status">{t("app.loading")}</p>
              : messages.length === 0 ? <div className="bc-chat-intro"><span className="bc-chat-intro-icon"><MessageOutlined aria-hidden="true" /></span><h3>{t("chat.startTitle")}</h3><p>{t("chat.startBody")}</p></div> : <div className="bc-chat-messages">
              {hasOlder && onLoadOlder && <button type="button" className="bc-chat-jump" onClick={onLoadOlder}>{t("chat.loadOlder")}</button>}
              {messages.map((message) => <Fragment key={message.id}>
                {/* Where the unread messages begin, as when the chat was opened (T-441); not before the very first message. */}
                {message.id === firstUnreadId && message.id !== messages[0]?.id && <div className="bc-chat-new-line" role="separator" aria-label={t("chat.newMessages")}><span>{t("chat.newMessages")}</span></div>}
                <div id={`bc-msg-${message.id}`} className="bc-chat-message-slot">
                {forwarding && !message.system && !message.deleted && <label className="bc-forward-pick">
                  <input type="checkbox" checked={forwarding.includes(message.id)} disabled={!forwarding.includes(message.id) && forwarding.length >= MAX_FORWARD}
                    onChange={(event) => setForwarding((current) => current && (event.target.checked ? [...current, message.id] : current.filter((id) => id !== message.id)))} />
                  {t("chat.forwardPick")}</label>}
                <LightboxContext.Provider value={setViewing}><ImageShareContext.Provider value={onShareImage && forwardTargets.length > 0 ? setSharingImage : null}>
                  <ChatMessageItem message={message} actions={actions} /></ImageShareContext.Provider></LightboxContext.Provider>
              </div></Fragment>)}
              {hasNewer && onLoadNewer && <button type="button" className="bc-chat-jump" onClick={onLoadNewer}>{t("chat.loadNewer")}</button>}
              {onJumpLatest && <button type="button" className="bc-chat-jump" onClick={onJumpLatest}>{t("chat.jumpLatest")}</button>}
              {!onJumpLatest && away && <button type="button" className="bc-chat-jump bc-chat-to-newest" onClick={() => {
                nearBottom.current = true;
                setAway(false);
                if (threadBody.current) threadBody.current.scrollTop = threadBody.current.scrollHeight;
              }}>{t("chat.jumpLatest")}</button>}
            </div>}
          </div>
          {typingText && <p className="bc-chat-typing" aria-live="polite">{typingText}</p>}
          {!readOnly && (scheduled?.length ?? 0) > 0 && <ScheduledList items={scheduled!} onCancel={onCancelScheduled} onUpdate={onUpdateScheduled} />}
          {viewing && images.some((image) => image.fileId === viewing) && <ImageLightbox images={images} startId={viewing} onClose={() => setViewing(null)}
            onShowMessage={(id) => { const slot = document.getElementById(`bc-msg-${id}`); slot?.scrollIntoView?.({ block: "center" }); slot?.querySelector<HTMLElement>("[tabindex], button")?.focus(); }} />}
          {sharingImage && onShareImage && <ForwardBar count={1} label={t("files.sharingImage", { name: sharingImage.name })} targets={forwardTargets}
            onCancel={() => setSharingImage(null)} onSend={async (target, note) => { await onShareImage(sharingImage.fileId, target, note); setSharingImage(null); }} />}
          {forwarding && onForward && <ForwardBar count={forwarding.length} targets={forwardTargets}
            files={messages.reduce((sum, message) => sum + (forwarding.includes(message.id) ? message.attachments?.length ?? 0 : 0), 0)} onCancel={() => setForwarding(null)}
            onSend={async (target, note) => {
              // Keep the order of the chat, not the order of picking.
              const ordered = messages.filter((message) => forwarding.includes(message.id)).map((message) => ({ messageId: message.id, fileIds: (message.attachments ?? []).map((file) => file.fileId) }));
              await onForward(ordered, target, note);
              setForwarding(null);
            }} />}
          {uploads.map((item) => <div key={item.id} className="bc-chat-replying" role={item.failed ? "alert" : "status"}>
            {item.failed ? <>
              <span>{t("chat.uploadFailed", { names: item.names.join(", ") })}</span>
              <button type="button" className="bc-chat-action" onClick={item.onRetry}>{t("chat.uploadRetry")}</button>
              <button type="button" className="bc-chat-action" onClick={item.onDismiss}>{t("chat.uploadDismiss")}</button>
            </> : <label>{t("chat.uploadingFiles", { names: item.names.join(", "), percent: item.total > 0 ? Math.floor((item.sent / item.total) * 100) : 100 })}
              <progress value={item.sent} max={Math.max(item.total, 1)} /></label>}
          </div>)}
          {uploadProgress && <div className="bc-chat-replying" role="status">
            <label>{t("files.uploading", { percent: Math.floor((uploadProgress.sent / uploadProgress.total) * 100) })}
              <progress value={uploadProgress.sent} max={uploadProgress.total} /></label>
          </div>}
          {replyingTo && !readOnly && <div className="bc-chat-replying" role="status"><span>{t("chat.replyingTo", { author: replyingTo.author })}</span> <q>{replyingTo.text}</q>{onCancelReply && <button type="button" className="bc-chat-action" onClick={onCancelReply}>{t("chat.cancel")}</button>}</div>}
          {selected.presenceUserId && !selected.readOnlyNotice && <PeerStatusNote userId={selected.presenceUserId} name={selected.title} />}
          {selected.externalRequest ? <ExternalRequestBar key={selected.id} state={selected.externalRequest} name={selected.title}
            risk={selected.externalRisk === true} colleague={selected.requestFromColleague === true}
            onDelete={selected.group && onDeleteRequest ? () => onDeleteRequest(selected.id) : undefined} onAnswer={(blocked) => onAnswerExternal?.(blocked)} onBlockAndReport={onBlockAndReport} />
          : selected.readOnlyNotice ? <p className="bc-chat-readonly" role="status">{selected.readOnlyNotice}</p> : onSend && <ChatComposer chatId={selected.id} key={`${selected.id}:${draftsReady}`} autoFocus={focusComposer} focusSignal={replyAt} hint={previewHint} attachmentsEnabled={attachmentsEnabled} loadCloudFiles={attachmentsEnabled ? loadCloudFiles : undefined} onSend={onSend} onTyping={onTyping}
            initialHtml={draft?.html} initialImportance={draft?.importance} draftClearedSignal={draftClearedSignal} onDraftChange={onDraftChange} importanceEnabled={Boolean(onDraftChange)} onSchedule={onSchedule}
            suggestScheduleFor={selected.presenceUserId ? { userId: selected.presenceUserId, name: selected.title } : undefined} onCreatePoll={onCreatePoll} onPraise={onPraise}
            mentionItems={mentionItems} searchPeople={findPeopleToShare} commands={(onListAction ? [
              selected.muted ? { name: "unmute", label: t("composer.command.unmute"), run: () => act(selected.id, "unmute") }
                : { name: "mute", label: t("composer.command.mute"), run: () => act(selected.id, "mute") },
              { name: "hide", label: t("composer.command.hide"), run: () => act(selected.id, "hide") },
            ] : []).concat(selected.group && onShowMembers ? [{ name: "participants", label: t("composer.command.participants"), run: onShowMembers }] : [],
              // "/meetnow — Start or join a quick meeting": in a chat, its video call (which joins one already going on).
              onCall ? [{ name: "meetnow", label: t("composer.command.meetnow"), run: () => onCall(true) }] : [], composerCommands)} />}
          </div>
        </> : <div className="bc-chat-no-selection"><span className="bc-chat-intro-icon"><MessageOutlined aria-hidden="true" /></span><h2>{unavailable ? t("chat.unavailableTitle") : loading ? t("app.loading") : t("chat.selectTitle")}</h2><p>{unavailable ? t("chat.unavailable") : loading ? t("app.loading") : t("chat.selectBody")}</p></div>}
      </section>
    </div>
  );
}

function matches(conversation: ConversationSummary, filter: ListFilter): boolean {
  switch (filter) {
    case "all": return true;
    case "unread": return Boolean(conversation.unread);
    case "chats": return !conversation.meeting;
    case "meetings": return Boolean(conversation.meeting);
    case "muted": return Boolean(conversation.muted);
    case "channels": return false;
  }
}
