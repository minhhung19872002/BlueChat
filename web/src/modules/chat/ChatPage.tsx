import { dateFormat } from "../../format";
import { withMessageId } from "../../api/messageId";
import { useAskBeforeLeaving } from "./useAskBeforeLeaving";
import { RemindersPanel, useReminders } from "./Reminders";
import { messageLink } from "./messageLink";
import { DraftsPanel, FollowedPanel, MentionsPanel, QuickViewsSection, type QuickView } from "./QuickViews";
import { DiscoverPanel } from "./Discover";
import { CatchUp, catchUpDeck, followedDeck } from "./CatchUp";
import { botsApi } from "../../api/bots";
import { TeamBotsSection } from "../teams/TeamBotsSection";
// The bots dialog is drawn as a meeting dialog (BUG-130).
import "../calendar/CalendarWorkspace.css";
import { type QueryClient, useInfiniteQuery, useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { MessageOutlined, MoreOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { WebhooksDialog } from "./WebhooksDialog";
import { RunWorkflow, WorkflowPlaceContext } from "./RunWorkflow";
import { WorkflowsDialog } from "./WorkflowsDialog";
import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { TFunction } from "i18next";
import { api } from "../../api/client";
import { withDlpReason } from "../../api/dlp";
import { channelTargets, forwardMessages } from "./forwarding";
import { forwardedViews } from "./ForwardedCopies";
import { nextDraftRevision } from "../../api/draftRevision";
import { CHANNEL_DRAFTS_KEY, channelDraftsApi, type ChannelDraft } from "../../api/channelDrafts";
import { ConversationType, Importance, MessageKind, ReminderStatus, type ChatSection, type Conversation, type Draft, type ChatMessage, type TeamTag, type Person, type UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { CHANNEL_DRAG, ChatWorkspace, hasFilters, type SearchFilters, type ChatTab, type ChatMessageView, type ConversationSummary, type ListAction, type SectionAction } from "./ChatWorkspace";
import { heldFiles, useHeldNames } from "./heldFiles";
import { useMessageThread } from "./useMessageThread";
import { useLinkParams } from "../deepLink";
import { AppTabFrame } from "../apps/AppTabFrame";
import { uploadFile } from "../../api/tus";
import { JoinChatDialog, JoinLinkSetting } from "./ChatJoinLink";
import type { CloudFile } from "./CloudFilePicker";
import type { ComposedMessage } from "./ChatComposer";
import { MembersPanel, type TagChoice } from "./ChatPeople";
import { NewChatPane } from "./NewChatPane";
import { findExistingChat, forgetNewChat, isOutsider, NEW_CHAT, putInDraft, type Typed } from "./newChat";
import { ChatFiles } from "./ChatFiles";
import { ChatRecordings } from "./ChatRecordings";
import { toggleListPreviews, useListPreviews } from "./listPreviews";
import { LinksPanel } from "./LinksPanel";
import { shortName } from "../../lib/shortName";
import { FirstUse } from "../../layout/FirstUse";
import { usePageVisible } from "../../lib/usePageVisible";
import { useNarrow } from "../../layout/useNarrow";
import { isPopOutWindow, popOut, usePopOutTitle } from "../../layout/popOut";
import { PollDialog } from "./PollDialog";
import { PraiseDialog } from "./PraiseDialog";
import { praiseApi } from "../../api/praise";
import { useAppAllowed } from "../apps/appAccess";
import { ChatWebsiteTabs } from "./ChatWebsiteTabs";
import { pollsApi } from "../../api/polls";
import { useCalls } from "../../media/CallProvider";
import { answeredRooms, roomEvent } from "./roomEvents";
import { systemText } from "./systemText";
import { useNavigate } from "react-router-dom";
import { messageReportsApi } from "../../api/messageReports";
import { trustOf } from "./TrustBadge";
import { PersonCardProvider } from "../../presence/PersonCard";
import { FileBesideContext, FileBesidePane, type BesideFile } from "./FileBeside";
import { ChatDetailsPane } from "./ChatDetailsPane";
import { ChatNotesPane } from "./ChatNotesPane";
import { usePersonActions } from "../../presence/usePersonActions";

const chatsKey = ["chats"] as const;
const LINK = /https?:\/\//i;

/** The server stops counting unread messages here (ChatLimits.MaxUnreadCount). */
const MAX_UNREAD = 100;

/** Page size of the saved list (the server default). */
const SAVED_PAGE = 50;

/** A message waiting for its files to finish uploading (T-314). */
interface UploadJob { id: string; conversationId: string; names: string[]; sent: number; total: number; failed: boolean; retry?: () => void }

/** How a chat was left (T-313): its tab, and whether the people panel, the details pane (T-910) or the notes (T-1023) were open. */
interface LeftAs { tab: ChatTab; members: boolean; details?: boolean; notes?: boolean }
const LEFT_AS_KEY = "bc.chatLeftAs";
/** The most recent chats kept; older ones come back as new. */
const LEFT_AS_KEPT = 200;

function readLeftAs(): Map<string, LeftAs> {
  try {
    const kept: unknown = JSON.parse(localStorage.getItem(LEFT_AS_KEY) ?? "[]");
    if (!Array.isArray(kept)) return new Map();
    return new Map(kept.filter((item): item is [string, LeftAs] => Array.isArray(item) && typeof item[0] === "string"
      && typeof item[1]?.tab === "string" && typeof item[1]?.members === "boolean"));
  } catch {
    return new Map();
  }
}

function keepLeftAs(all: Map<string, LeftAs>, id: string, left: LeftAs) {
  all.delete(id);
  all.set(id, left);
  while (all.size > LEFT_AS_KEPT) all.delete(all.keys().next().value!);
  try { localStorage.setItem(LEFT_AS_KEY, JSON.stringify([...all])); } catch { /* storage full or off: this session still remembers */ }
}

export default function ChatPage() {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const currentUserId = useSession((state) => state.me?.userId);
  const isGuest = useSession((state) => state.me?.isGuest) ?? false;
  // The messaging policy decides whether people can be removed from group chats (T-006, BUG-097).
  const canRemoveMembers = useSession((state) => state.me?.removeGroupChatMembers) ?? false;
  // Editing and deleting sent messages, as the messaging policy allows (BUG-133).
  const canEditSent = useSession((state) => state.me?.editSentMessages) !== false;
  const canDeleteSent = useSession((state) => state.me?.deleteSentMessages) !== false;
  // Bots' messages, as my messaging policy allows (T-631; off by default).
  const canDeleteBot = useSession((state) => state.me?.deleteBotMessages) === true;
  // A supervisor deletes anyone's message in group and meeting chats (T-674).
  const canDeleteAny = useSession((state) => state.me?.deleteAnyChatMessage) === true;
  const priorityChatControl = useSession((state) => state.me?.priorityChatControl) === true;
  const groupChatImages = useSession((state) => state.me?.groupChatImages) !== false;
  const chatAllowed = useSession((state) => state.me?.chat) !== false;
  // Calls, as the calling policy allows (BUG-134).
  const canCall = useSession((state) => state.me?.privateCalling) !== false;
  const websiteAllowed = useAppAllowed("website");
  // Combined view (T-015, docs/00 D66): the teams and channels I am in, under my chats; a channel opens in its team.
  const combined = useSession((state) => state.settings?.chatLayout) === "combined";
  const pollsAllowed = useAppAllowed("polls");
  const webhooksAllowed = useAppAllowed("incomingWebhook");
  const workflowsAllowed = useAppAllowed("workflows") && !isGuest;
  // The teams' channels are also places to forward to (T-024), so the list is read in either layout.
  const myTeams = useQuery({ queryKey: ["teams"], queryFn: () => api.teams() });
  // Tags of my teams for the new chat's "To" (T-036); each team's tags are read once while the page is open.
  const tagCache = useRef(new Map<string, Promise<TeamTag[]>>());
  const chatWithGroups = useSession((state) => state.me?.chatWithGroups) === true;
  const searchTags = useCallback(async (query: string): Promise<TagChoice[]> => {
    const text = query.trim().toLocaleLowerCase();
    const teams = (myTeams.data ?? []).filter((team) => !team.archived);
    const lists = await Promise.all(teams.map(async (team) => {
      let tags = tagCache.current.get(team.id);
      if (!tags) { tags = api.teamTags(team.id).catch(() => []); tagCache.current.set(team.id, tags); }
      return (await tags).filter((tag) => tag.name.toLocaleLowerCase().includes(text)).map((tag) => ({
        id: tag.id, name: tag.name, place: team.name,
        people: tag.members.filter((member) => member.userId !== currentUserId)
          .map((member) => ({ userId: member.userId, displayName: member.displayName, email: member.email, isGuest: member.role === 2 })),
      }));
    }));
    // "Chat with groups" (T-635): directory groups too, as the messaging policy allows.
    const groups = chatWithGroups ? (await api.chatGroups(query.trim()).catch(() => [])).map((group) => ({
      id: `group:${group.id}`, name: group.displayName, place: group.mail ?? "", people: group.people, group: true,
    })) : [];
    return [...lists.flat().slice(0, 10), ...groups];
  }, [chatWithGroups, currentUserId, myTeams.data]);
  const channelPlaces = useMemo(() => channelTargets(myTeams.data ?? []), [myTeams.data]);
  // A link (from the activity feed) opens a chat at a message: ?c=<chat>&s=<sequence>&m=<message>.
  const params = useLinkParams();
  const [link] = useState(() => {
    const chat = params?.get("c");
    return chat ? { chat, sequence: params?.get("s") ? Number(params.get("s")) : null, message: params?.get("m") ?? null } : null;
  });
  const [selectedId, setSelectedId] = useState<string | null>(link?.chat ?? null);
  const openNotesOf = useRef(link && params?.get("notes") === "1" ? link.chat : null);
  // Combined layout (T-015, docs/00 D66): a channel opens right here in the chat pane, in place of a chat.
  const [openChannel, setOpenChannel] = useState<{ teamId: string; channelId: string } | null>(null);
  const openChannelHere = useCallback((teamId: string, channelId: string) => { setNewChat(false); setOpenChannel({ teamId, channelId }); }, []);
  const [webhooksFor, setWebhooksFor] = useState<string | null>(null);
  const [workflowsFor, setWorkflowsFor] = useState<string | null>(null);
  const [workflowFromMessage, setWorkflowFromMessage] = useState(false);
  const [botsFor, setBotsFor] = useState<string | null>(null);
  const [pollOpen, setPollOpen] = useState(false);
  const [praiseOpen, setPraiseOpen] = useState(false);
  const calls = useCalls();
  const pendingJump = useRef(link?.sequence != null ? { sequence: link.sequence, message: link.message } : null);
  // Everyone typing in the open chat (T-941), each for a few seconds after their last key.
  const [typing, setTyping] = useState<{ conversationId: string; userId: string; after: number; until: number }[]>([]);
  const [anchor, setAnchor] = useState<number | null>(null);
  const [focusId, setFocusId] = useState<string | null>(null);
  const [searchQuery, setSearchQuery] = useState<string | null>(null);
  const [searchTerm, setSearchTerm] = useState("");
  const [searchFiles, setSearchFiles] = useState(false);
  const [searchFilters, setSearchFilters] = useState<SearchFilters>({});
  // ?new=1 (T-451): a window opened to start a chat opens on "New chat".
  // The chat just started from "New chat": the cursor goes to its message box (T-935).
  const [startedId, setStartedId] = useState<string | null>(null);
  const [newChat, setNewChat] = useState(() => params?.get("new") === "1" && !params.get("c"));
  // A group chat's join link opened (T-642): ?join=<token>.
  const [joining, setJoining] = useState(() => params?.get("join") ?? null);
  const [showMembers, setShowMembers] = useState(false);
  const [tab, setTab] = useState<ChatTab>("chat");
  // Chat details pane (T-749).
  const [detailsOpen, setDetailsOpen] = useState(false);
  // The group chat's notes (T-1023).
  const [notesOpen, setNotesOpen] = useState(false);
  // A file opened beside this chat (T-824); it belongs to the chat it was opened in.
  const [beside, setBeside] = useState<{ chat: string; file: BesideFile } | null>(null);
  const openBeside = useCallback((file: BesideFile) => {
    if (!selectedId) return;
    setDetailsOpen(false);
    setNotesOpen(false);
    setBeside({ chat: selectedId, file: { fileId: file.fileId, name: file.name, contentType: file.contentType } });
  }, [selectedId]);
  const me = useSession((state) => state.me);
  // Each chat comes back as it was left (T-313; Microsoft Support "What's new in Microsoft Teams", June 2026, read 2026-12-13: "Chat layout
  // and open panels are kept when moving between conversations"): its open tab and whether its people panel was open, kept on this
  // device so a reload brings them back too.
  const leftAs = useRef<Map<string, LeftAs> | null>(null);
  leftAs.current ??= readLeftAs();
  const current = useRef<{ id: string | null; tab: ChatTab; members: boolean; details: boolean; notes: boolean }>({ id: null, tab: "chat", members: false, details: false, notes: false });
  current.current = { id: current.current.id, tab, members: showMembers, details: detailsOpen, notes: notesOpen };
  useEffect(() => {
    const before = current.current;
    if (before.id) keepLeftAs(leftAs.current!, before.id, { tab: before.tab, members: before.members, details: before.details, notes: before.notes });
    const back = selectedId ? leftAs.current!.get(selectedId) : undefined;
    // Mentioned in the notes (T-1023): the entry opens them, whatever was open before.
    const noted = selectedId !== null && openNotesOf.current === selectedId;
    openNotesOf.current = null;
    current.current = { id: selectedId, tab: back?.tab ?? "chat", members: back?.members ?? false, details: back?.details ?? false, notes: noted || (back?.notes ?? false) };
    setTab(back?.tab ?? "chat");
    setShowMembers(!noted && (back?.members ?? false));
    setDetailsOpen(!noted && (back?.details ?? false));
    setNotesOpen(noted || (back?.notes ?? false));
  }, [selectedId]);
  const photosOnly = tab === "photos";
  // Messages whose files are still going up (T-314): the composer is free meanwhile; each is sent once its files are in.
  const [uploads, setUploads] = useState<UploadJob[]>([]);
  useAskBeforeLeaving(uploads.length > 0); // a reload would lose them (T-314)
  const selectedRef = useRef(selectedId);
  selectedRef.current = selectedId;
  const [replyingTo, setReplyingTo] = useState<string | null>(null);
  // The open quick view (T-047); Saved and Reminders are two of them.
  const [quickView, setQuickView] = useState<QuickView | null>(null);
  const [catchingUp, setCatchingUp] = useState(false);
  const followedForCatchUp = useQuery({ queryKey: ["me", "followed-posts"], queryFn: api.followedPosts });
  const showSaved = quickView === "saved";
  const showReminders = quickView === "reminders";
  const reminderList = useReminders();
  const dueReminders = (reminderList.data ?? []).filter((item) => item.status === ReminderStatus.Due).length;
  const [savedWhere, setSavedWhere] = useState<"All" | "Chats" | "Channels">("All");
  const [urgentAlert, setUrgentAlert] = useState<{ conversationId: string; text: string } | null>(null);
  const self = useQuery({ queryKey: ["chat", "self"], queryFn: api.selfConversation, staleTime: Infinity });
  const channelDrafts = useQuery({ queryKey: CHANNEL_DRAFTS_KEY, queryFn: channelDraftsApi.list, enabled: self.isSuccess });
  const drafts = useQuery({ queryKey: ["chat", "drafts"], queryFn: api.drafts, enabled: self.isSuccess });
  const chats = useQuery({ queryKey: chatsKey, queryFn: api.conversations, enabled: self.isSuccess });
  const catchUpCount = catchUpDeck(chats.data ?? [], "recent").length + followedDeck(followedForCatchUp.data ?? []).length;
  // Same prefix as chatsKey, so every list refresh also refreshes the hidden ones.
  const [listSearching, setListSearching] = useState(false);
  const hidden = useQuery({ queryKey: [...chatsKey, "hidden"], queryFn: async () => (await api.allConversations()).filter((chat) => chat.hidden),
    enabled: self.isSuccess && listSearching });
  const sections = useQuery({ queryKey: ["chat", "sections"], queryFn: api.sections, enabled: self.isSuccess });
  const members = useQuery({ queryKey: ["chat", selectedId ?? "none", "members"], queryFn: () => api.members(selectedId!), enabled: selectedId !== null });
  // Who praise here can be for (T-537): the others in the chat.
  const praisePeople = useMemo(() => (members.data ?? []).filter((member) => member.userId !== currentUserId)
    .map((member) => ({ userId: member.userId, displayName: member.displayName })), [members.data, currentUserId]);
  const sharedFiles = useQuery({
    queryKey: ["chat", selectedId ?? "none", "files", photosOnly],
    queryFn: () => api.chatFiles(selectedId!, photosOnly),
    enabled: selectedId !== null && (tab === "files" || tab === "photos"),
  });
  // The Links tab (T-345).
  const sharedLinks = useQuery({
    queryKey: ["chat", selectedId ?? "none", "links"],
    queryFn: () => api.chatLinks(selectedId!),
    enabled: selectedId !== null && tab === "links",
  });
  const scheduled = useQuery({ queryKey: ["chat", selectedId ?? "none", "scheduled"], queryFn: () => api.scheduled(selectedId!), enabled: selectedId !== null });
  // A chat I left tells me nothing new: who read what, its tabs (BUG-186).
  const leftSelected = chats.data?.some((conversation) => conversation.id === selectedId && conversation.hasLeft) === true;
  const receipts = useQuery({ queryKey: ["chat", selectedId ?? "none", "receipts"], queryFn: () => api.receipts(selectedId!), enabled: selectedId !== null && chats.isSuccess && !leftSelected });
  const pinned = useQuery({ queryKey: ["chat", selectedId ?? "none", "pinned"], queryFn: () => api.pinnedMessage(selectedId!), enabled: selectedId !== null });
  // Newest saved first, 50 per page; the next page starts before the oldest one shown.
  const saved = useInfiniteQuery({
    queryKey: ["chat", "saved", savedWhere],
    queryFn: ({ pageParam }) => api.savedMessages(pageParam, savedWhere),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.length === SAVED_PAGE ? last[last.length - 1]!.savedAt : undefined,
    enabled: showSaved,
  });
  const narrow = useNarrow();
  const thread = useMessageThread(selectedId, anchor);
  const search = useQuery({
    queryKey: ["chat", selectedId ?? "none", "search", searchTerm, searchFiles, searchFilters],
    queryFn: () => api.search(selectedId!, searchTerm.trim(), searchFiles, searchFilters),
    enabled: selectedId !== null && searchQuery !== null
      && (searchTerm.trim().length >= 2 || ((searchFiles || hasFilters(searchFilters)) && searchTerm.trim().length === 0)),
  });

  // Files attached and not sent count as a draft too (T-971); what was typed says more, so it comes first.
  const heldNames = useHeldNames();
  const draftOf = useMemo(() => new Map([...[...heldNames].map(([id, files]) => [id, files.slice(0, 60)] as const),
    ...(drafts.data ?? []).filter((draft) => draft.text.trim()).map((draft) => [draft.conversationId, draft.text.trim().slice(0, 60)] as const)]),
  [drafts.data, heldNames]);
  // The newest message under each chat (T-359): "You: …" for mine, the sender's first name in a group, the text alone one-on-one.
  const listPreviews = useListPreviews();
  const listPreview = useCallback((conversation: Conversation) => {
    // A message with no text carries an app's card (T-359) or files only.
    const text = conversation.lastPreview || t(conversation.lastCard ? "chat.previewCard" : "chat.previewFile");
    if (conversation.lastSenderId === currentUserId) return t("chat.previewMine", { text });
    // A meeting chat hiding attendee names gives an attendee's name as empty (T-508).
    const name = conversation.lastSenderName === "" ? t("call.hiddenAttendee") : conversation.lastSenderName;
    if (conversation.type === ConversationType.OneOnOne || !name) return text;
    return t("chat.previewFrom", { name: shortName(name), text });
  }, [currentUserId, t]);
  const conversations = useMemo<ConversationSummary[]>(() => (chats.data ?? []).map((conversation) => ({
    id: conversation.id,
    title: conversation.id === self.data?.id ? t("chat.self")
      : conversation.external ? t("chat.externalTitle", { name: conversation.title ?? "" }) : conversation.title ?? t("chat.conversation"),
    // A chat with unsent text says so, like an e-mail draft; otherwise the unread count.
    subtitle: draftOf.get(conversation.id) ? t("chat.draftLabel", { text: draftOf.get(conversation.id) })
      : listPreviews && conversation.lastSenderId && conversation.lastPreview != null ? listPreview(conversation)
      : conversation.unreadCount >= MAX_UNREAD ? t("chat.unreadMany") : conversation.unreadCount > 0 ? t("chat.unread", { count: conversation.unreadCount }) : undefined,
    readOnlyNotice: conversation.hasLeft ? t("chat.left")
      // Chat turned off by the messaging policy (T-634): chats and meeting chats only show what was said.
      : !chatAllowed && conversation.id !== self.data?.id && conversation.type !== ConversationType.ChannelThread ? t("chat.chatOff") : undefined,
    pinned: conversation.pinnedOrder !== null,
    muted: conversation.mutedUntil !== null && new Date(conversation.mutedUntil) > new Date(),
    unread: conversation.unreadCount > 0 || conversation.markedUnread,
    lastAt: conversation.lastMessageAt,
    mentioned: Boolean(conversation.mentionedUnread),
    meeting: conversation.type === ConversationType.Meeting,
    group: conversation.type === ConversationType.Group,
    direct: conversation.type === ConversationType.OneOnOne,
    imageVersion: conversation.imageVersion,
    // A one-on-one chat shows the other person's presence.
    // (Blocking someone of another organisation hides their status too, T-239.)
    presenceUserId: conversation.type === ConversationType.OneOnOne && conversation.externalState !== 2
      ? (conversation.directUserOneId === currentUserId ? conversation.directUserTwoId : conversation.directUserOneId) : null,
    externalRequest: conversation.externalState === 1 ? "pending" as const : conversation.externalState === 2 ? "blocked" as const : undefined,
    externalRisk: conversation.externalState === 1 && conversation.impersonationSuspected === true,
    // A request from a colleague under priority account chat control (T-743).
    requestFromColleague: conversation.externalState !== undefined && conversation.externalState !== 0 && conversation.external !== true,
    blockable: conversation.type === ConversationType.OneOnOne && (conversation.external === true || priorityChatControl),
  })), [chats.data, chatAllowed, currentUserId, draftOf, listPreview, listPreviews, self.data?.id, t, priorityChatControl]);
  // People who left or were removed are named from the former members (BUG-096), current members win.
  const formerMembers = useQuery({ queryKey: ["chat", selectedId ?? "none", "former-members", members.data?.length], queryFn: () => api.formerMembers(selectedId!),
    enabled: selectedId !== null && members.data !== undefined });
  const names = useMemo(() => new Map([...(formerMembers.data ?? []), ...(members.data ?? [])].map((member) => [member.userId, member.displayName || t("call.hiddenAttendee")])),
    [members.data, formerMembers.data, t]);
  // Trust badges by the names of guests and people from other organisations (T-329).
  const trusts = useMemo(() => new Map((members.data ?? []).flatMap((member) => { const kind = trustOf(member); return kind ? [[member.userId, kind] as const] : []; })),
    [members.data]);
  const seenUpTo = receipts.data?.available ? receipts.data.seenUpTo ?? 0 : null;
  // Previews load lazily per message that contains a web link; the server caches pages for a day.
  const linked = useMemo(() => thread.messages.filter((message) => !message.isDeleted && LINK.test(message.bodyText)), [thread.messages]);
  const previews = useQueries({
    queries: linked.map((message) => ({
      queryKey: ["chat", message.conversationId, "preview", message.id, message.changeSequence],
      queryFn: () => api.linkPreview(message.conversationId, message.id),
      staleTime: Infinity,
      retry: false,
    })),
  });
  const previewById = new Map(linked.map((message, index) => [message.id, previews[index]?.data ?? null]));
  const previewKey = previews.map((preview) => preview.dataUpdatedAt).join(",");
  // The rooms this chat was asked to check in to (T-1049) and nobody has answered for yet.
  const answered = useMemo(() => answeredRooms(thread.messages.map((message) => message.event)), [thread.messages]);
  const messageViews = useMemo<ChatMessageView[]>(() => thread.messages
    .map((message) => {
      const asked = message.event?.type === "room.checkIn" ? roomEvent(message.event.title) : null;
      const roomCheckIn = asked && !answered.has(`${asked.meetingId}|${asked.startAt}`) && Date.now() < new Date(asked.releaseAt).getTime() + 60_000
        ? { meetingId: asked.meetingId, startAt: asked.startAt } : undefined;
      const preview = previewById.get(message.id);
      return { ...toMessageView(message, currentUserId, t, seenUpTo, names), authorTrust: message.senderId ? trusts.get(message.senderId) : undefined,
        preview: preview ? { ...preview, image: preview.hasImage ? { conversationId: message.conversationId, messageId: message.id } : undefined } : undefined, ...(roomCheckIn ? { roomCheckIn } : {}) };
    }),
  // previewKey stands for previewById, which is rebuilt on every render.
  [currentUserId, thread.messages, answered, names, trusts, seenUpTo, t, previewKey]);

  const conversationTitleRef = useRef<(id: string) => string>(() => "");
  const titles = useMemo(() => new Map(conversations.map((conversation) => [conversation.id, conversation.title])), [conversations]);
  usePopOutTitle(selectedId && !newChat ? titles.get(selectedId) : null);
  // A window of its own that started a chat becomes that chat's window: a reload shows it, not "New chat" (BUG-169).
  useEffect(() => {
    if (selectedId && !newChat && isPopOutWindow() && params?.get("c") !== selectedId) {
      window.history.replaceState(window.history.state, "", `/chat?c=${encodeURIComponent(selectedId)}&popout=1`);
    }
  }, [newChat, selectedId, params]);
  conversationTitleRef.current = (id: string) => titles.get(id) ?? t("chat.conversation");
  const person = useCallback((userId: string) => userId === currentUserId ? t("chat.you") : names.get(userId) ?? t("posts.someone"), [currentUserId, names, t]);
  const mentionItems = useMemo(() => [
    { id: "everyone", label: t("chat.everyone") },
    ...(members.data ?? []).filter((member) => member.userId !== currentUserId).map((member) => ({ id: member.userId, label: member.displayName })),
  ], [currentUserId, members.data, t]);
  const replyMessage = thread.messages.find((message) => message.id === replyingTo);
  const selectedChat = chats.data?.find((conversation) => conversation.id === selectedId);
  // "Collaborative notes are available in Teams group chats" (T-1023).
  const hasNotes = selectedChat?.type === ConversationType.Group && !selectedChat.hasLeft;
  // An app's tab of the open chat (D87); another chat, or the tab gone (removed, or its app turned off), goes back to the messages.
  const chatTabs = useQuery({ queryKey: ["chats", selectedId ?? "none", "tabs"], queryFn: () => api.chatTabs(selectedId!), enabled: selectedId !== null && selectedChat !== undefined && !selectedChat.hasLeft });
  const shownApp = tab.startsWith("app:") ? (chatTabs.data ?? []).find((item) => `app:${item.id}` === tab && item.app) : undefined;
  useEffect(() => {
    if (tab.startsWith("app:") && chatTabs.isSuccess && !shownApp) setTab("chat");
  }, [tab, chatTabs.isSuccess, shownApp]);
  // The first unread message as it was when the chat was opened: opening it reads it at once, yet the way back to where
  // reading stopped stays offered (BUG-104). Taken once per chat opened.
  const [unreadAtOpen, setUnreadAtOpen] = useState<{ id: string; sequence: number | null } | null>(null);
  useEffect(() => {
    if (!selectedChat) return;
    setUnreadAtOpen((current) => current?.id === selectedChat.id ? current
      : { id: selectedChat.id, sequence: selectedChat.unreadCount > 0 ? selectedChat.lastReadSequence + 1 : null });
  }, [selectedChat]);
  const firstUnread = unreadAtOpen?.id === selectedId ? unreadAtOpen.sequence : null;
  const formatWhen = useCallback((iso: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso)), [i18n.language]);
  const searchResults = useMemo(() => (search.data ?? []).map((message) => ({
    id: message.id, sequence: message.sequence, author: person(message.senderId), when: formatWhen(message.sentAt),
    // A forwarded copy may be all there is, or where the words were found (BUG-302).
    text: [message.bodyText, ...(message.forwarded ?? []).map((copy) => [copy.senderName, copy.bodyText].filter(Boolean).join(": "))].filter(Boolean).join(" · "),
    files: message.attachments.map((attachment) => attachment.name),
  })), [formatWhen, person, search.data]);
  const jumpTo = useCallback((sequence: number, id: string | null) => {
    const loaded = thread.messages.find((message) => message.sequence === sequence);
    if (!loaded) setAnchor(sequence);
    setFocusId(loaded?.id ?? id);
  }, [thread.messages]);
  useEffect(() => {
    if (!pendingJump.current || selectedId !== link?.chat || thread.messages.length === 0) return;
    const { sequence, message } = pendingJump.current;
    pendingJump.current = null;
    jumpTo(sequence, message);
  }, [jumpTo, link?.chat, selectedId, thread.messages.length]);
  // After jumping, focus the message once its page is in.
  useEffect(() => {
    if (anchor === null || focusId !== null) return;
    const target = thread.messages.find((message) => message.sequence >= anchor);
    if (target) setFocusId(target.id);
  }, [anchor, focusId, thread.messages]);
  const pinnedView = pinned.data ? {
    author: person(pinned.data.message.senderId),
    text: pinned.data.message.isDeleted ? t("chat.deleted") : pinned.data.message.bodyText,
    sequence: pinned.data.message.sequence,
    id: pinned.data.message.id,
  } : null;
  const savedViews = useMemo(() => showSaved ? (saved.data?.pages.flat() ?? []).map((item) => {
    const channelOf = item.teamId && item.channelId ? { teamId: item.teamId, channelId: item.channelId } : null;
    const team = channelOf ? myTeams.data?.find((entry) => entry.id === channelOf.teamId) : undefined;
    const channel = team?.channels.find((entry) => entry.id === channelOf?.channelId);
    return {
      id: item.message.id,
      conversationId: item.conversationId,
      conversationTitle: channelOf ? (team && channel ? `# ${channel.name} · ${team.name}` : t("chat.savedChannel")) : titles.get(item.conversationId) ?? t("chat.conversation"),
      author: person(item.message.senderId),
      text: item.message.bodyText,
      deleted: item.message.isDeleted,
      // A channel message opens at its post in the channel and is unsaved through the channel (T-027).
      ...(channelOf ? {
        open: () => navigate(`/teams?team=${channelOf.teamId}&channel=${channelOf.channelId}&post=${item.conversationId}`),
        unsave: async () => {
          await api.setPostMessageSaved(channelOf.teamId, channelOf.channelId, item.conversationId, item.message.id, false);
          await queryClient.invalidateQueries({ queryKey: ["chat", "saved"] });
        },
      } : {}),
    };
  }) : null, [myTeams.data, navigate, person, queryClient, saved.data, showSaved, t, titles]);

  useEffect(() => {
    setReplyingTo(null);
    setAnchor(null);
    setFocusId(null);
    setSearchQuery(null);
    setSearchTerm("");
    setSearchFiles(false);
    setSearchFilters({});
  }, [selectedId]);
  // Search as the user types, after a short pause.
  useEffect(() => {
    const timer = window.setTimeout(() => setSearchTerm(searchQuery ?? ""), 300);
    return () => window.clearTimeout(timer);
  }, [searchQuery]);
  useEffect(() => setUrgentAlert((current) => current?.conversationId === selectedId ? null : current), [selectedId]);
  const draft = drafts.data?.find((item) => item.conversationId === selectedId) ?? null;
  // The selected chat's draft was there and is now gone (sent or cleared on another tab or device).
  const [draftClearedSignal, setDraftClearedSignal] = useState(0);
  const hadDraft = useRef<{ chat: string | null; present: boolean }>({ chat: null, present: false });
  useEffect(() => {
    const present = draft !== null;
    if (hadDraft.current.chat === selectedId && hadDraft.current.present && !present) setDraftClearedSignal((value) => value + 1);
    hadDraft.current = { chat: selectedId, present };
  }, [draft, selectedId]);
  const saveDraft = useCallback((text: string, importance: number, html: string, revision: number) => {
    if (!selectedId) return;
    void api.saveDraft(selectedId, text, replyingTo, importance, html, revision).catch(() => undefined);
  }, [replyingTo, selectedId]);

  // The chat last seen in the list, the one being looked for among the hidden ones, and the one that was.
  const inList = useRef<string | null>(null);
  const looking = useRef<string | null>(null);
  const [looked, setLooked] = useState<string | null>(null);
  useEffect(() => {
    // Only once the list has loaded: before that it is empty, and a chat opened from a link would be dropped.
    if (!chats.isSuccess) return;
    if (inList.current !== selectedId) inList.current = null;
    if (selectedId && conversations.some((conversation) => conversation.id === selectedId)) {
      inList.current = selectedId;
      looking.current = null;
      setLooked(null);
      return;
    }
    // A hidden chat someone asks for (a person's card, a search, "New chat") comes back to the list (BUG-331); one hidden while it is open goes.
    if (selectedId && !inList.current && looked !== selectedId) {
      if (looking.current === selectedId) return;
      looking.current = selectedId;
      void (async () => {
        if (!(await api.allConversations()).some((chat) => chat.id === selectedId && chat.hidden)) return;
        await api.unhideConversation(selectedId);
        await queryClient.invalidateQueries({ queryKey: chatsKey });
      })().catch(() => undefined).then(() => setLooked(selectedId));
      return;
    }
    // One pane at a time on a phone: the list is shown until a chat is chosen, which would otherwise count as read unseen (BUG-182).
    // A chat chosen since this was drawn stays chosen: the one just made was dropped with the list read again for it (BUG-214).
    setSelectedId((current) => current === selectedId ? (narrow ? null : conversations[0]?.id ?? null) : current);
  }, [chats.isSuccess, conversations, looked, narrow, queryClient, selectedId]);

  // Each message brings several notices (the message, my own reading of it): the list is read once for those that come together (BUG-357).
  const listReload = useRef<{ timer: number | null; sections: boolean }>({ timer: null, sections: false });
  const reloadList = useCallback((withSections: boolean) => {
    const waiting = listReload.current;
    waiting.sections ||= withSections;
    if (waiting.timer !== null) return;
    waiting.timer = window.setTimeout(() => {
      waiting.timer = null;
      // The open chat's tabs share the prefix but have their own notice.
      void queryClient.invalidateQueries({ queryKey: chatsKey, predicate: (query) => query.queryKey[2] !== "tabs" });
      if (waiting.sections) void queryClient.invalidateQueries({ queryKey: ["chat", "sections"] });
      waiting.sections = false;
    }, 200);
  }, [queryClient]);
  useEffect(() => () => {
    if (listReload.current.timer !== null) window.clearTimeout(listReload.current.timer);
    listReload.current.timer = null;
  }, []);
  useEffect(() => {
    const unsubscribe = onEvent((event: UserEvent) => {
      if (event.type === "chat.list.changed") reloadList(true);
      if (event.type === "chat.scheduled.sent" || event.type === "chat.scheduled.failed") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "scheduled"] });
      if (event.type === "channel.draft.changed") void queryClient.invalidateQueries({ queryKey: CHANNEL_DRAFTS_KEY });
      if (event.type === "chat.draft.changed") void queryClient.invalidateQueries({ queryKey: ["chat", "drafts"] });
      if (event.type === "chat.urgent.reminder") {
        const conversationId = typingConversation(event.payload);
        if (conversationId) setUrgentAlert({ conversationId, text: t("chat.urgentFrom", { author: conversationTitleRef.current(conversationId) }) });
      }
      if (event.type === "chat.read") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "receipts"] });
      if (event.type === "chat.pin.changed") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "pinned"] });
      if (event.type === "chat.message.created" || event.type === "chat.message.updated") {
        // Edits and reactions do not change the list. A new ordinary message in a chat the list already has is applied in
        // place, so a person with many chats does not download the whole list for every message; anything else reloads.
        if (event.type === "chat.message.created" && !applyNewMessage(queryClient, event.payload, currentUserId)) {
          reloadList(false);
        }
        // An edit or delete of the newest message changes the list's preview (T-359).
        if (event.type === "chat.message.updated" && applyChangedNewest(queryClient, event.payload) === "reload") {
          reloadList(false);
        }
        if (typingConversation(event.payload) === selectedId) {
          void thread.catchUp().catch(() => undefined);
          // Someone was added, removed or left: who is in the chat, and what a person new to it is called (BUG-184).
          if (event.type === "chat.message.created" && (event.payload as { message?: { kind?: number } } | null)?.message?.kind === MessageKind.System) {
            void queryClient.invalidateQueries({ queryKey: ["chat", selectedId, "members"] });
            void queryClient.invalidateQueries({ queryKey: ["chat", selectedId, "former-members"] });
          }
        }
      }
      if (event.type === "chat.typing") {
        const conversationId = typingConversation(event.payload);
        const userId = typingUser(event.payload);
        if (!conversationId || !userId || userId === currentUserId) return;
        if (conversationId !== selectedId) return;
        const next = { conversationId, userId, after: newestSequence.current, until: Date.now() + TYPING_MS };
        // Who started first stays first, so the line does not jump about.
        setTyping((current) => current.some((item) => item.userId === userId && item.conversationId === conversationId)
          ? current.map((item) => item.userId === userId && item.conversationId === conversationId ? next : item) : [...current, next]);
      }
    });
    return unsubscribe;
  }, [currentUserId, queryClient, reloadList, selectedId, thread.catchUp]);
  useEffect(() => {
    if (typing.length === 0) return;
    const wait = Math.min(...typing.map((item) => item.until)) - Date.now();
    const timer = window.setTimeout(() => setTyping((current) => current.filter((item) => item.until > Date.now())), Math.max(0, wait) + 20);
    return () => window.clearTimeout(timer);
  }, [typing]);

  // Reading position moves only when the newest messages are on screen.
  // Their message is in: they are no longer typing it (BUG-178).
  const newestMessage = thread.messages.at(-1);
  const newestSequence = useRef(0);
  newestSequence.current = newestMessage?.sequence ?? 0;
  const typingNow = typing.filter((item) => item.conversationId === selectedId
    && !thread.messages.some((message) => message.senderId === item.userId && message.sequence > item.after)).map((item) => item.userId);
  // Seen by a person: the newest messages are in view (not scrolled away from) and the page is not behind another window or tab (BUG-317).
  const [atBottom, setAtBottom] = useState(true);
  const visible = usePageVisible();
  const shown = useRef<{ chat: string | null; sequence: number }>({ chat: null, sequence: 0 });
  if (shown.current.chat !== selectedId) shown.current = { chat: selectedId, sequence: 0 };
  if (thread.atNewest && atBottom && visible) shown.current.sequence = thread.messages.at(-1)?.sequence ?? 0;
  const newestShown = shown.current.sequence;
  // Read when the read is sent, without re-sending reads when only this changes (that would clear "mark as unread").
  // Choosing a chat in the list reads it again, even the one already open that was marked unread (BUG-098).
  const [opened, setOpened] = useState(0);
  const atNewestRef = useRef(thread.atNewest);
  atNewestRef.current = thread.atNewest;
  useEffect(() => {
    if (!selectedId || !newestShown || newChat) return; // nothing is read behind "New chat"
    const readToNewest = atNewestRef.current;
    void api.markConversationRead(selectedId, newestShown)
      .then(({ lastReadSequence }) => {
        // Read up to the newest message: nothing is unread, set it in place. Otherwise the server knows the rest.
        const list = queryClient.getQueryData<Conversation[]>(chatsKey);
        if (readToNewest && list?.some((chat) => chat.id === selectedId) && queryClient.isFetching({ queryKey: chatsKey, exact: true }) === 0) {
          queryClient.setQueryData<Conversation[]>(chatsKey, list.map((chat) => chat.id !== selectedId ? chat
            : { ...chat, unreadCount: 0, markedUnread: false, mentionedUnread: false, lastReadSequence: Math.max(chat.lastReadSequence, lastReadSequence) }));
        } else {
          void queryClient.invalidateQueries({ queryKey: chatsKey });
        }
      })
      .catch(() => undefined);
  }, [newestShown, queryClient, selectedId, opened, newChat]);

  // The files I opened lately first (T-708: "Select from the list of recently opened files"), then every file I can read.
  const loadCloudFiles = useCallback(async () => {
    const [opened, recent] = await Promise.all([api.filesOverview("recentlyOpened").catch(() => []), api.filesOverview("recent")]);
    return [...opened.slice(0, 20).map((hit) => ({ ...hit, recentlyOpened: true })), ...recent];
  }, []);
  const sendTo = useCallback(async (selectedId: string, replyingTo: string | null, { text, html, importance, files, cloudFiles = [], draftRevision }: { text: string; html: string; importance: number; files: File[];
    cloudFiles?: CloudFile[]; draftRevision: number }) => {
    if (files.length > 0 || cloudFiles.length > 0) {
      // Files go up in the background (T-314; Microsoft Support "What's new in Microsoft Teams", August-September 2026, read 2026-12-13:
      // files upload in the background and appear in the conversation "as soon as they're ready"): the composer is free at once, and the
      // message is sent when its files are in, with its client id fixed now so a retry never sends it twice. A failure stays with a retry.
      // Files chosen from BlueChat (T-335) are copied here by the server; they count as done once copied.
      const job: UploadJob = { id: crypto.randomUUID(), conversationId: selectedId, names: [...files.map((file) => file.name), ...cloudFiles.map((file) => file.name)], sent: 0,
        total: files.reduce((sum, file) => sum + file.size, 0) + cloudFiles.reduce((sum, file) => sum + file.size, 0), failed: false };
      const copied = new Map<string, string>();
      const clientMessageId = crypto.randomUUID();
      const conversationId = selectedId;
      const options = { ...(replyingTo ? { replyToMessageId: replyingTo } : {}), ...(importance ? { importance } : {}), ...(html ? { html } : {}), draftRevision };
      const update = (change: Partial<UploadJob>) => setUploads((current) => current.map((item) => item.id === job.id ? { ...item, ...change } : item));
      const fileIds = new Map<number, string>();
      const run = async () => {
        update({ failed: false });
        try {
          let done = files.filter((_, index) => fileIds.has(index)).reduce((sum, file) => sum + file.size, 0);
          for (const [index, file] of files.entries()) {
            if (fileIds.has(index)) continue;
            fileIds.set(index, await uploadFile(conversationId, file, (progress) => update({ sent: done + progress.sent })));
            done += file.size;
            update({ sent: done });
          }
          for (const file of cloudFiles) {
            if (copied.has(file.fileId)) continue;
            copied.set(file.fileId, (await api.copyFileToChat(conversationId, file.fileId)).id);
            done += file.size;
            update({ sent: done });
          }
          const attachmentIds = [...files.map((_, index) => fileIds.get(index)!), ...cloudFiles.map((file) => copied.get(file.fileId)!)];
          const sent: ChatMessage = await withDlpReason((reason) => api.sendMessage(conversationId, clientMessageId, text,
            reason ? { ...options, attachmentIds, dlpOverrideReason: reason } : { ...options, attachmentIds }), (title) => window.prompt(title || t("chat.dlpReason")));
          setUploads((current) => current.filter((item) => item.id !== job.id));
          if (selectedRef.current === conversationId) thread.merge([sent]);
          await queryClient.invalidateQueries({ queryKey: chatsKey });
        } catch {
          update({ failed: true });
        }
      };
      job.retry = () => void run();
      setUploads((current) => [...current, job]);
      queryClient.setQueryData<Draft[]>(["chat", "drafts"], (current) => current?.filter((item) => item.conversationId !== selectedId));
      setReplyingTo(null);
      void run();
      return;
    }
    const attachmentIds: string[] = [];
    const options = { ...(replyingTo ? { replyToMessageId: replyingTo } : {}), ...(importance ? { importance } : {}), ...(html ? { html } : {}),
      ...(attachmentIds.length ? { attachmentIds } : {}), draftRevision };
    // The next message, written while this one is on its way, is not a reply too (BUG-170); a reply begun since stays.
    setReplyingTo((now) => now === replyingTo ? null : now);
    // A DLP policy that allows overriding asks why it is sent anyway (T-254); without a reason it stays unsent.
    const sent: ChatMessage = await withMessageId([selectedId, text, html, importance, replyingTo], (clientMessageId) => withDlpReason(
      (reason) => api.sendMessage(selectedId, clientMessageId, text, reason ? { ...options, dlpOverrideReason: reason } : options),
      (title) => window.prompt(title || t("chat.dlpReason")))).catch((error: unknown) => {
      if (selectedRef.current === selectedId) setReplyingTo((now) => now ?? replyingTo);
      throw error;
    });
    queryClient.setQueryData<Draft[]>(["chat", "drafts"], (current) => current?.filter((item) => item.conversationId !== selectedId));
    // Sending returns to the newest messages, where the sent one appears.
    if (anchor !== null && selectedRef.current === selectedId) setAnchor(null);
    else thread.merge([sent]);
    // Not waited for: the next message in the queue goes as soon as this one is in (BUG-170).
    void queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [anchor, queryClient, t, thread.merge]);
  const send = useCallback(async (message: ComposedMessage) => { if (selectedId) await sendTo(selectedId, replyingTo, message); }, [replyingTo, selectedId, sendTo]);

  /** Replaces the cached copy of a message with the server's answer, unless the cache already holds a newer change. */
  const applyChange = useCallback((changed: ChatMessage) => thread.merge([changed]), [thread.merge]);
  const edit = useCallback(async (id: string, text: string, html: string, importance?: number) => {
    if (selectedId) {
      applyChange(await withDlpReason((reason) => api.editMessage(selectedId, id, text, html, importance, reason),
        (title) => window.prompt(title || t("chat.dlpReason"))));
    }
  }, [applyChange, selectedId, t]);
  const remove = useCallback(async (id: string) => {
    if (selectedId) applyChange(await api.deleteMessage(selectedId, id));
  }, [applyChange, selectedId]);
  const restore = useCallback(async (id: string) => {
    if (selectedId) applyChange(await api.restoreMessage(selectedId, id));
  }, [applyChange, selectedId]);
  const react = useCallback(async (id: string, emoji: string, present: boolean) => {
    if (selectedId) applyChange(await api.setReaction(selectedId, id, emoji, present));
  }, [applyChange, selectedId]);

  const pin = useCallback(async (id: string | null) => {
    if (!selectedId) return;
    queryClient.setQueryData(["chat", selectedId, "pinned"], await api.setPinnedMessage(selectedId, id));
  }, [queryClient, selectedId]);
  const saveMessage = useCallback(async (id: string) => {
    if (!selectedId) return;
    await api.setMessageSaved(selectedId, id, true);
    await queryClient.invalidateQueries({ queryKey: ["chat", "saved"] });
  }, [queryClient, selectedId]);
  const unsave = useCallback(async (conversationId: string, id: string) => {
    await api.setMessageSaved(conversationId, id, false);
    await queryClient.invalidateQueries({ queryKey: ["chat", "saved"] });
  }, [queryClient]);
  const forward = useCallback(async (chosen: { messageId: string; fileIds: string[] }[], targetId: string, note: string) => {
    if (!selectedId) return;
    const sources = chosen.map((item) => ({ conversationId: selectedId, ...item }));
    await forwardMessages(sources, targetId, note, (title) => window.prompt(title || t("chat.dlpReason")));
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient, selectedId, t]);

  // One image to another chat or channel (T-542): a copy of the file there, sent with the note.
  const shareImage = useCallback(async (fileId: string, targetId: string, note: string) => {
    const [kind, teamId, channelId] = targetId.split(":");
    if (kind === "channel" && teamId && channelId) {
      const copy = await api.copyFileToChannel(teamId, channelId, fileId);
      await api.createPost(teamId, channelId, crypto.randomUUID(), null, note, null, [copy.id]);
      return;
    }
    const copy = await api.copyFileToChat(targetId, fileId);
    await api.sendMessage(targetId, crypto.randomUUID(), note, { attachmentIds: [copy.id] });
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient]);

  const scheduledViews = useMemo(() => (scheduled.data ?? []).map((item) => ({ id: item.id, text: item.text, when: formatWhen(item.sendAt), sendAt: item.sendAt, failed: item.status === 2, reason: item.failureReason })),
    [formatWhen, scheduled.data]);
  const schedule = useCallback(async ({ text, html, importance }: { text: string; html: string; importance: number }, sendAt: Date) => {
    if (!selectedId) return;
    await api.schedule(selectedId, text, sendAt.toISOString(), importance, replyingTo, html);
    setReplyingTo(null);
    await api.saveDraft(selectedId, "", null, 0, "", nextDraftRevision()).catch(() => undefined);
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId, "scheduled"] });
  }, [queryClient, replyingTo, selectedId]);
  const updateScheduled = useCallback(async (id: string, text: string, sendAt: Date) => {
    // Same text keeps its formatting; new text from the plain field is sent as plain text.
    const current = scheduled.data?.find((item) => item.id === id);
    await api.updateScheduled(id, text, sendAt.toISOString(), current && current.text === text ? current.html ?? null : null);
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "scheduled"] });
  }, [queryClient, scheduled.data, selectedId]);
  const cancelScheduled = useCallback(async (id: string) => {
    await api.cancelScheduled(id);
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "scheduled"] });
  }, [queryClient, selectedId]);

  // Goes to a chat from "New chat", ready to write.
  const enterChat = useCallback(async (id: string) => {
    await queryClient.invalidateQueries({ queryKey: chatsKey });
    keepLeftAs(leftAs.current!, id, { ...(leftAs.current!.get(id) ?? { members: false }), tab: "chat" });
    if (selectedRef.current === id) setTab("chat");
    forgetNewChat();
    setOpenChannel(null);
    setNewChat(false);
    setStartedId(id);
    setSelectedId(id);
  }, [queryClient]);
  const findExisting = useCallback(async (people: Person[], title: string) => {
    const found = await findExistingChat(queryClient, people, title, currentUserId);
    return found && { id: found.id, title: found.type === ConversationType.Self ? t("chat.self") : found.title ?? t("chat.conversation") };
  }, [currentUserId, queryClient, t]);
  const openExisting = useCallback(async (id: string, typed: Typed) => {
    const held = heldFiles(NEW_CHAT);
    await putInDraft(queryClient, id, typed, held.files, held.cloud);
    await enterChat(id);
  }, [enterChat, queryClient]);
  // A group made whose first message was refused: sent again, it goes there and not to a second group (T-993).
  const made = useRef<{ key: string; id: string; added: Set<string> } | null>(null);
  const startChat = useCallback(async (people: Person[], title: string, message: ComposedMessage) => {
    const inside = people.filter((person) => !isOutsider(person)).map((person) => person.userId);
    const outside = people.filter(isOutsider).map((person) => person.email!);
    const make = async () => {
      if (people.length === 1) return (await (outside[0] ? api.externalConversation(outside[0]) : api.directConversation(inside[0]!))).id;
      const key = JSON.stringify([title, ...inside].sort());
      if (made.current?.key !== key) made.current = { key, id: (await api.groupConversation(title, inside)).id, added: new Set() };
      const group = made.current;
      for (const address of outside.filter((item) => !group.added.has(item))) {
        await api.addExternalMember(group.id, address);
        group.added.add(address);
      }
      return group.id;
    };
    const id = (people.length > 1 ? (await findExisting(people, title))?.id : undefined) ?? await make();
    await sendTo(id, null, message);
    made.current = null;
    await enterChat(id);
  }, [enterChat, findExisting, sendTo]);
  const bots = useQuery({ queryKey: ["bots", "available"], queryFn: botsApi.available, enabled: newChat && !isGuest });
  const openBotChat = useCallback(async (botId: string) => enterChat((await botsApi.chat(botId)).id), [enterChat]);
  const refreshMembers = useCallback(async () => {
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "members"] });
    await queryClient.invalidateQueries({ queryKey: chatsKey });
    await thread.catchUp();
  }, [queryClient, selectedId, thread.catchUp]);
  const membersPanel = showMembers && selectedId && selectedChat ? <MembersPanel
    title={selectedChat.unnamed ? "" : selectedChat.title ?? ""}
    members={(members.data ?? []).map((member) => ({ userId: member.userId, displayName: member.displayName, self: member.userId === currentUserId,
      trust: trustOf(member) }))}
    search={api.people}
    onAdd={async (people, history, days) => {
      await api.addMembers(selectedId, people.map((person) => person.userId), history === "none" ? 0 : history === "days" ? 1 : 2, days);
      await refreshMembers();
    }}
    onAddExternal={async (address) => { await api.addExternalMember(selectedId, address); await refreshMembers(); }}
    onRemove={canRemoveMembers ? async (userId) => { await api.removeMember(selectedId, userId); await refreshMembers(); } : undefined}
    onRename={async (title) => { await api.rename(selectedId, title); await refreshMembers(); }}
    onLeave={async (removeHistory) => {
      await api.leave(selectedId, removeHistory);
      setShowMembers(false);
      if (removeHistory) await queryClient.invalidateQueries({ queryKey: chatsKey }); else await refreshMembers();
    }}
    onImage={!groupChatImages ? undefined : async (file) => {
      const fileId = file ? await uploadFile(selectedId, file) : null;
      await api.setConversationImage(selectedId, fileId);
      await refreshMembers();
    }}
    joinLink={selectedChat.external ? undefined : <JoinLinkSetting conversationId={selectedId} canChange={me?.groupChatJoinLinks === true && !isGuest} />}
    onClose={() => setShowMembers(false)} /> : null;

  const sectionAction = useCallback(async (action: SectionAction) => {
    const list = sections.data ?? [];
    switch (action.type) {
      case "create": {
        const name = window.prompt(t("chat.sections.namePrompt"))?.trim();
        if (!name) return;
        const created = await api.createSection(name);
        if (action.conversationId) await api.moveToSection(action.conversationId, created.id);
        break;
      }
      case "rename": {
        const current = list.find((section) => section.id === action.id);
        const name = window.prompt(t("chat.sections.namePrompt"), current?.name)?.trim();
        if (!name || name === current?.name) return;
        await api.renameSection(action.id, name);
        break;
      }
      case "delete":
        if (!window.confirm(t("chat.sections.deleteConfirm"))) return;
        await api.deleteSection(action.id);
        break;
      case "move": {
        const ids = list.map((section) => section.id);
        const from = ids.indexOf(action.id);
        const to = from + action.direction;
        if (from < 0 || to < 0 || to >= ids.length) return;
        [ids[from], ids[to]] = [ids[to]!, ids[from]!];
        await api.reorderSections(ids);
        break;
      }
      case "reorder":
        await api.reorderSections(action.ids).catch(() => undefined);
        break;
      case "assign":
        await api.moveToSection(action.conversationId, action.sectionId);
        break;
      case "order":
        // 409 sections_changed (changed on another device) just reloads.
        await api.reorderSectionChats(action.sectionId, action.conversationIds).catch(() => undefined);
        break;
    }
    await queryClient.invalidateQueries({ queryKey: ["chat", "sections"] });
  }, [queryClient, sections.data, t]);

  const listAction = useCallback(async (id: string, action: ListAction) => {
    // Removing a chat's history (T-478) cannot be undone: asked once more.
    if (action === "removeHistory" && !window.confirm(t("chat.removeHistoryConfirm"))) return;
    // Leaving a meeting's chat (T-589); its organiser is refused by the server, with the reason shown.
    // Group chats too, and "remove chat history" when leaving (T-745): asked in the list's Leave dialog.
    if (action === "leave" || action === "leaveRemoveHistory") {
      try {
        await api.leave(id, action === "leaveRemoveHistory");
      } catch (error) {
        const refusal = error as { title?: string; code?: string };
        window.alert(refusal.title || refusal.code || String(error));
      }
      await queryClient.invalidateQueries({ queryKey: chatsKey });
      return;
    }
    // "More options > Block" / "Unblock" (T-743): blocking says once what it means.
    if (action === "block" || action === "unblock") {
      if (action === "block" && !window.confirm(t("chat.blockConfirm"))) return;
      await api.answerExternal(id, action === "block");
      await queryClient.invalidateQueries({ queryKey: chatsKey });
      void queryClient.invalidateQueries({ queryKey: ["me", "blocked-contacts"] });
      return;
    }
    await api.listAction(id, action);
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient, t]);

  const unhide = useCallback(async (id: string) => {
    await api.unhideConversation(id);
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient]);
  const hiddenChats = useMemo(() => (hidden.data ?? []).map((chat) => ({ id: chat.id, title: chat.title ?? t("chat.conversation") })), [hidden.data, t]);
  const reorderPinned = useCallback(async (ids: string[]) => {
    await api.reorderPins(ids).catch(() => undefined);
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient]);
  const movePinned = useCallback(async (id: string, direction: -1 | 1) => {
    const ids = (chats.data ?? []).filter((chat) => chat.pinnedOrder !== null)
      .sort((a, b) => a.pinnedOrder! - b.pinnedOrder!).map((chat) => chat.id);
    const from = ids.indexOf(id);
    const to = from + direction;
    if (from < 0 || to < 0 || to >= ids.length) return;
    [ids[from], ids[to]] = [ids[to]!, ids[from]!];
    // 409 pins_changed (another device pinned meanwhile) just reloads the list.
    await api.reorderPins(ids).catch(() => undefined);
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [chats.data, queryClient]);

  const notifyTyping = useCallback(async () => {
    if (selectedId) await api.notifyTyping(selectedId);
  }, [selectedId]);

  // A channel filed in (or taken out of) a section of the chat list (T-014).
  const moveChannel = (teamId: string, channelId: string, sectionId: string | null) => {
    void api.moveChannelToSection(teamId, channelId, sectionId).then((list) => queryClient.setQueryData(["chat", "sections"], list)).catch(() => undefined);
  };
  const workflowPlace = useMemo(() => selectedId && workflowsAllowed
    ? { onCreate: () => { setWorkflowFromMessage(true); setWorkflowsFor(selectedId); } } : null, [selectedId, workflowsAllowed]);
  // Profile cards from people's names (T-344): chat or call them in their one-to-one chat.
  const personActions = usePersonActions();
  return <PersonCardProvider actions={personActions}>
    {joining && <JoinChatDialog token={joining} onClose={() => setJoining(null)} onOpen={(id) => {
      setJoining(null);
      void queryClient.invalidateQueries({ queryKey: chatsKey });
      setOpenChannel(null);
      setSelectedId(id);
    }} />}
    {workflowsFor && <WorkflowsDialog start={workflowFromMessage ? 3 : 0} target={{ conversationId: workflowsFor }} places={[...conversations.filter((chat) => !chat.readOnlyNotice), ...channelPlaces]} onClose={() => { setWorkflowsFor(null); setWorkflowFromMessage(false); }} />}
    {webhooksFor && <WebhooksDialog target={{ conversationId: webhooksFor }} onClose={() => setWebhooksFor(null)} />}
    {botsFor && <div className="bc-meeting-dialog" role="dialog" aria-label={t("bots.chatTitle")}>
      <h2>{t("bots.chatTitle")}</h2>
      <TeamBotsSection chatId={botsFor} canManage />
      <div className="bc-meeting-actions"><button type="button" className="bc-primary" onClick={() => setBotsFor(null)}>{t("call.dismiss")}</button></div>
    </div>}
    <WorkflowPlaceContext.Provider value={workflowPlace}>
    <FileBesideContext.Provider value={openBeside}>
    <ChatWorkspace conversations={conversations} selectedId={openChannel || newChat ? null : selectedId} messages={messageViews}
    onSelect={(id) => { setOpenChannel(null); setNewChat(false); setSelectedId(id); setOpened((n) => n + 1); }} onWebhooks={webhooksAllowed ? setWebhooksFor : undefined} onWorkflows={workflowsAllowed ? setWorkflowsFor : undefined}
    workflowsOn={selectedId && workflowsAllowed ? (messageId) => <RunWorkflow conversationId={selectedId} messageId={messageId} /> : undefined}
    onBots={isGuest ? undefined : setBotsFor}
    mainOverride={combined && openChannel ? <Suspense fallback={<p className="bc-chat-status">{t("app.loading")}</p>}>
      <ChannelPane embedded={openChannel} /></Suspense> : undefined}
    channelsSection={combined && (myTeams.data ?? []).length > 0 ? <TeamsAndChannels teams={myTeams.data!} sections={sections.data ?? []} onMove={moveChannel}
      onOpen={openChannelHere} openId={openChannel?.channelId ?? null} /> : null}
    sectionChannel={combined ? (id) => {
      const found = (myTeams.data ?? []).flatMap((team) => team.archived ? [] : team.channels.map((channel) => ({ team, channel }))).find((entry) => entry.channel.id === id);
      return found ? <ChannelEntry team={found.team} channel={found.channel} sections={sections.data ?? []} onMove={moveChannel}
        onOpen={openChannelHere} open={openChannel?.channelId === found.channel.id} /> : null;
    } : undefined} onDropChannel={combined ? moveChannel : undefined} forwardChannels={channelPlaces}
    onSend={send} onTyping={notifyTyping} onEdit={canEditSent ? edit : undefined} onDelete={canDeleteSent ? remove : undefined} onRestore={canDeleteSent ? restore : undefined} onReact={react} onListAction={listAction} onMovePinned={movePinned} onReorderPinned={reorderPinned} hiddenChats={hiddenChats} onUnhide={unhide} onListSearching={setListSearching}
    onReply={setReplyingTo} onPin={isGuest ? undefined : (id) => pin(id)} onUnpin={isGuest ? undefined : () => pin(null)}
    onDeleteBot={canDeleteBot ? remove : undefined}
    onDeleteAny={canDeleteAny && (selectedChat?.type === ConversationType.Group || selectedChat?.type === ConversationType.Meeting) ? remove : undefined}
    onCopyLink={selectedChat?.copyOff ? undefined : async (id) => {
      const message = thread.messages.find((item) => item.id === id);
      if (!message || !selectedId || !navigator.clipboard) throw new Error("copy");
      await navigator.clipboard.writeText(messageLink(selectedId, message.sequence, id));
    }}
    onDeleteRequest={(id) => {
      // Asked in the bar first (T-844), with "Block and report" beside it.
      void api.leave(id, true).then(() => queryClient.invalidateQueries({ queryKey: chatsKey }));
    }}
    onAnswerExternal={(blocked) => { if (selectedId) void api.answerExternal(selectedId, blocked).then(() => queryClient.invalidateQueries({ queryKey: chatsKey })); }}
    onBlockAndReport={(() => {
      // A request that looks like impersonation (T-330): their latest message goes to the organisation's reports as phishing, then they are blocked.
      const theirs = [...thread.messages].reverse().find((message) => message.senderId && message.senderId !== currentUserId && !message.isDeleted);
      return selectedId && theirs ? async () => {
        await messageReportsApi.report(selectedId, theirs.id, "phishing", "").catch(() => undefined);
        await api.answerExternal(selectedId, true);
        await queryClient.invalidateQueries({ queryKey: chatsKey });
      } : undefined;
    })()} onSave={saveMessage} copyOff={selectedChat?.copyOff === true} onForward={selectedChat?.forwardingOff ? undefined : forward}
      onShareImage={selectedChat?.forwardingOff ? undefined : shareImage}
    pinnedMessage={pinnedView} replyingTo={replyMessage ? { author: person(replyMessage.senderId), text: replyMessage.bodyText } : null}
    onCancelReply={() => setReplyingTo(null)} draft={draft ? { html: draft.html ?? escapeDraft(draft.text), importance: draft.importance } : null} draftsReady={!drafts.isLoading} mentionItems={mentionItems} onDraftChange={saveDraft} draftClearedSignal={draftClearedSignal} urgentAlert={urgentAlert}
    scheduled={scheduledViews} onSchedule={schedule} onCancelScheduled={cancelScheduled} onUpdateScheduled={updateScheduled}
    onCreatePoll={selectedId && pollsAllowed ? () => setPollOpen(true) : undefined}
    onPraise={selectedId && praisePeople.length > 0 ? () => setPraiseOpen(true) : undefined}
    onCall={canCall && selectedId && selectedChat && !selectedChat.hasLeft
      && (selectedChat.type === ConversationType.OneOnOne || selectedChat.type === ConversationType.Group)
      ? (video) => void calls.start(selectedId, video) : undefined}
    onShareScreen={canCall && selectedId && !calls.inCall && selectedChat && !selectedChat.hasLeft
      && (selectedChat.type === ConversationType.OneOnOne || selectedChat.type === ConversationType.Group)
      ? () => void calls.startSharing(selectedId) : undefined}
    saved={savedViews} hasMoreSaved={saved.hasNextPage} onLoadMoreSaved={() => void saved.fetchNextPage()} onToggleSaved={() => setQuickView((open) => open === "saved" ? null : "saved")}
    quickViews={{
      section: <>
        {catchUpCount > 0 && <button type="button" className="bc-catchup-open" aria-pressed={catchingUp}
          onClick={() => { setQuickView(null); setCatchingUp((open) => !open); }}>{t("chat.catchUp.open", { count: catchUpCount })}</button>}
        <QuickViewsSection selected={quickView} onSelect={(view) => { setCatchingUp(false); setQuickView(view); }} drafts={drafts.data ?? []} channelDrafts={channelDrafts.data} />
      </>,
      panel: catchingUp ? <CatchUp conversations={chats.data ?? []} titleOf={(id) => titles.get(id) ?? t("chat.conversation")} nameOf={person}
          onOpen={(id) => { setCatchingUp(false); setSelectedId(id); }} onClose={() => setCatchingUp(false)}
          onOpenPost={(post) => navigate(`/teams?team=${post.teamId}&channel=${post.channelId}&post=${post.postId}`)} />
        : quickView === "mentions" ? <MentionsPanel /> : quickView === "tagMentions" ? <MentionsPanel tagsOnly /> : quickView === "followed" ? <FollowedPanel /> : quickView === "discover" ? <DiscoverPanel />
        : quickView === "reminders" ? <RemindersPanel nameOf={person} />
        : quickView === "drafts" ? <DraftsPanel drafts={drafts.data ?? []} channelDrafts={channelDrafts.data}
          onDiscard={(id) => {
            queryClient.setQueryData<Draft[]>(["chat", "drafts"], (current) => current?.filter((item) => item.conversationId !== id));
            void api.saveDraft(id, "", null, 0, "", nextDraftRevision()).catch(() => undefined);
          }}
          onDiscardChannel={(gone) => {
            queryClient.setQueryData<ChannelDraft[]>(CHANNEL_DRAFTS_KEY, (current) => current?.filter((item) => item !== gone));
            void channelDraftsApi.save(gone.teamId, gone.channelId, gone.postId, { text: "" }).catch(() => undefined);
          }} titleOf={(id) => titles.get(id) ?? t("chat.conversation")} onOpen={(id) => { setQuickView(null); setSelectedId(id); }} />
        : null,
    }}
    reminders={{ open: showReminders, due: dueReminders, panel: <RemindersPanel nameOf={person} />, onSet: (messageId, at) => api.setReminder(messageId, at.toISOString()), onToggle: () => setQuickView((open) => open === "reminders" ? null : "reminders") }} onUnsave={unsave}
    savedWhere={savedWhere} onSavedWhereChange={setSavedWhere} attachmentsEnabled loadCloudFiles={loadCloudFiles}
    typingText={typingNow.length === 0 ? undefined : typingNow.length === 1 ? t("chat.typingName", { name: person(typingNow[0]!) })
      : typingNow.length === 2 ? t("chat.typingTwo", { first: shortName(person(typingNow[0]!)), second: shortName(person(typingNow[1]!)) }) : t("chat.typingMany", { count: typingNow.length })}
    hasOlder={thread.hasOlder} hasNewer={thread.hasNewer} onLoadOlder={thread.loadOlder} onLoadNewer={thread.loadNewer}
    onJumpLatest={anchor !== null ? () => { setAnchor(null); setFocusId(null); } : undefined}
    focusMessageId={focusId} onAtNewest={setAtBottom}
    unreadJump={firstUnread !== null && !thread.messages.some((message) => message.sequence === firstUnread) ? () => jumpTo(firstUnread, null) : undefined}
    firstUnreadId={firstUnread !== null ? thread.messages.find((message) => message.sequence === firstUnread)?.id ?? null : null}
    search={searchQuery === null ? null : { query: searchQuery, results: searchResults, loading: search.isFetching, hasAttachment: searchFiles }}
    onSearchChange={setSearchQuery} onSearchFilesChange={setSearchFiles}
    searchFilters={searchFilters} onSearchFiltersChange={setSearchFilters}
    searchPeople={[...names.entries()].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name))} onJumpTo={jumpTo}
    onReport={(messageId, reason, note) => messageReportsApi.report(selectedId!, messageId, reason, note)}
    onMarkAllRead={() => void (async () => {
      // A batch per call; ask again while some were left (at most a few rounds).
      for (let round = 0; round < 10 && (await api.markAllChatsRead()).changed >= 200; round++);
      await queryClient.invalidateQueries({ queryKey: chatsKey });
    })().catch(() => undefined)}
    uploads={uploads.filter((item) => item.conversationId === selectedId).map((item) => ({ ...item,
      onRetry: () => item.retry?.(), onDismiss: () => setUploads((current) => current.filter((other) => other.id !== item.id)) }))}
    onReadBy={async (id) => selectedId ? (await api.readBy(selectedId, id)).map(person) : []}
    onCardAction={(id, action) => selectedId ? api.cardAction(selectedId, id, action) : Promise.reject(new Error("no chat"))}
    sections={sections.data ?? []} onSectionAction={sectionAction}
    onNewChat={chatAllowed ? () => setNewChat((open) => !open) : undefined}
    firstUse={chats.isSuccess && !newChat && conversations.every((chat) => chat.id === self.data?.id) && <FirstUse screen="chat" icon={<MessageOutlined />} note={chatAllowed ? undefined : t("firstUse.chatOff")}>
      {chatAllowed && <button type="button" onClick={() => setNewChat(true)}>{t("people.newChat")}</button>}</FirstUse>}
    newChatPane={newChat ? <NewChatPane search={api.people} searchTags={searchTags} findExisting={findExisting} onOpen={openExisting} onStart={startChat}
      onClose={() => { setNewChat(false); if (isPopOutWindow() && !selectedId) window.close(); /* a window opened to start a chat (T-454) */ }}
      allowOutside={!isGuest} bots={bots.data ?? []} onBot={isGuest ? undefined : openBotChat} loadCloudFiles={loadCloudFiles} /> : null}
    focusComposer={selectedId !== null && selectedId === startedId}
    onBack={narrow ? () => setSelectedId(null) : undefined}
    onShowMembers={() => setShowMembers((open) => !open)}
    onPopOut={selectedId && !isPopOutWindow() ? () => popOut(selectedId) : undefined}
    composerCommands={[
      { name: "settings", label: t("composer.command.settings"), run: () => navigate("/settings") },
      { name: "notifications", label: t("composer.command.notifications"), run: () => navigate("/settings#notifications") },
      { name: "apps", label: t("composer.command.apps"), run: () => navigate("/apps") },
      // "/workflows — Set up and manage workflows." (T-911)
      ...(selectedId && workflowsAllowed ? [{ name: "workflows", label: t("composer.command.workflows"), run: () => setWorkflowsFor(selectedId) }] : []),
      // "/window — Open in a new window": this chat on its own in another window of the app.
      ...(selectedId ? [{ name: "window", label: t("composer.command.window"), run: () => {
        popOut(selectedId);
      } }] : []),
      // "/leavechat — Leave the current chat" (T-114): group chats, after asking, as the people panel's Leave does.
      ...(selectedId && selectedChat?.type === ConversationType.Group ? [{ name: "leavechat", label: t("composer.command.leavechat"), run: () => {
        if (window.confirm(t("composer.command.leaveConfirm"))) void api.leave(selectedId).then(refreshMembers).catch(() => undefined);
      } }] : []),
    ]}
    tab={tab} onTabChange={setTab}
    tabsExtra={selectedId && !selectedChat?.hasLeft && <ChatWebsiteTabs key={selectedId} conversationId={selectedId} canChange={!isGuest} websiteAllowed={!isGuest && websiteAllowed}
      selected={tab} onOpen={(id) => setTab(`app:${id}`)} />}
    tabContent={shownApp?.app && selectedId ? <AppTabFrame key={shownApp.id} name={shownApp.name} app={shownApp.app}
      context={{ user: { displayName: me?.displayName ?? "", loginHint: me?.email ?? null }, tenant: { name: me?.tenantName ?? "" },
        chat: { id: selectedId, name: selectedChat?.title ?? "" } }} />
      : tab === "links" ? <LinksPanel loading={sharedLinks.isLoading}
        links={(sharedLinks.data ?? []).map((link) => ({ ...link, author: person(link.sentBy), when: formatWhen(link.sentAt) }))}
        onShowMessage={(link) => { const found = sharedLinks.data?.find((item) => item.messageId === link.messageId); setTab("chat"); if (found) jumpTo(found.sequence, found.messageId); }} />
      : <>{!photosOnly && selectedId && <ChatRecordings conversationId={selectedId} />}<ChatFiles key={`${selectedId}|${photosOnly}`} chatName={selectedChat?.title ?? ""} photos={photosOnly} loading={sharedFiles.isLoading}
      files={(sharedFiles.data ?? []).map((file) => ({ ...file, author: person(file.sentBy), when: formatWhen(file.sentAt) }))} /></>}
    threadPanel={beside && beside.chat === selectedId ? <FileBesidePane key={beside.file.fileId} file={beside.file} onClose={() => setBeside(null)} />
      : membersPanel ?? (detailsOpen && selectedId ? <ChatDetailsPane key={selectedId} conversationId={selectedId} members={members.data ?? []}
      onClose={() => setDetailsOpen(false)} onSeeAllPeople={() => { setDetailsOpen(false); setShowMembers(true); }}
      onSeeShared={(next) => { setDetailsOpen(false); setTab(next); }} onJump={(sequence, id) => jumpTo(sequence, id)} />
      : notesOpen && hasNotes ? <ChatNotesPane key={selectedId} conversationId={selectedId!} canEdit={!isGuest} external={selectedChat?.external}
        nameOf={(id) => id === currentUserId ? t("chat.you") : names.get(id) ?? ""} onClose={() => setNotesOpen(false)} /> : null)}
    onToggleNotes={hasNotes ? () => { setShowMembers(false); setDetailsOpen(false); setBeside(null); setNotesOpen((open) => !open); } : undefined} notesOpen={notesOpen}
    findPeopleToShare={api.people}
    detailsOpen={detailsOpen} onToggleDetails={selectedId ? () => { setShowMembers(false); setNotesOpen(false); setDetailsOpen((open) => !open); } : undefined}
    loading={self.isLoading || chats.isLoading} loadingMessages={thread.loading} />
    </FileBesideContext.Provider>
    </WorkflowPlaceContext.Provider>
    {selectedId && praiseOpen && <PraiseDialog open people={praisePeople} onClose={() => setPraiseOpen(false)}
      onSend={(praise, clientMessageId) => praiseApi.inChat(selectedId, praise, clientMessageId).then(() => queryClient.invalidateQueries({ queryKey: chatsKey }))} />}
    {selectedId && <PollDialog open={pollOpen} onClose={() => setPollOpen(false)} onCreate={async (poll) => { await pollsApi.createInChat(selectedId, poll); }} />}
  </PersonCardProvider>;
}

/** How long someone counts as typing after their last key. */
const TYPING_MS = 4_000;

type Translate = TFunction;

/** seenUpTo is null when read receipts do not apply to this chat; own messages then carry no status. */
/** names maps member ids to display names; anyone not in it (their name is still being asked for) is "someone". */
export function toMessageView(message: ChatMessage, currentUserId: string | undefined, t: Translate, seenUpTo: number | null = null,
  names: ReadonlyMap<string, string> = new Map()): ChatMessageView {
  // An app's own message (an outgoing webhook's answer, a bot's, T-211) is the app's: not the person's own, shown under the app's name.
  const byApp = Boolean(message.byApp && message.via);
  const own = message.senderId === currentUserId && !byApp;
  const person = (userId: string) => userId === currentUserId ? t("chat.you") : names.get(userId) ?? t("posts.someone");
  if (message.kind === MessageKind.System && message.event) {
    // A ready recording links to its player; its id is the event's title (T-174).
    const link = message.event.type === "recording.ready" && message.event.title
      ? { href: `/recordings/${message.event.title}`, label: t("recording.watch"), recordingId: message.event.title } : undefined;
    return { id: message.id, sentAt: message.sentAt, author: "", text: systemText(message.event, person, t, message.event.actorId === currentUserId), files: [], own, system: true, link };
  }

  return {
    id: message.id,
    sentAt: message.sentAt,
    author: byApp ? message.via! : message.guestName ?? person(message.senderId),
    ...(message.guestName ? { guest: true } : {}),
    ...(byApp || own || message.guestName || !message.senderId ? {} : { authorId: message.senderId }),
    text: message.bodyText,
    html: message.bodyHtml || undefined,
    attachments: message.attachments,
    poll: message.poll ?? null,
    card: message.card ?? null,
    via: message.via ?? null,
    byApp,
    purged: message.purged ?? false,
    files: [],
    own,
    edited: message.editedAt !== null,
    importance: message.importance === Importance.Urgent ? "urgent" : message.importance === Importance.Important ? "important" : undefined,
    status: own && seenUpTo !== null && !message.isDeleted ? (message.sequence <= seenUpTo ? "seen" : "sent") : undefined,
    quote: message.replyTo ? { author: message.replyTo.guestName ?? person(message.replyTo.senderId), text: message.replyTo.preview, deleted: message.replyTo.isDeleted } : undefined,
    forwarded: message.forwarded ? forwardedViews(message.forwarded, currentUserId, t("chat.you"), person) : undefined,
    deleted: message.isDeleted,
    reactions: message.reactions.map((reaction) => ({
      emoji: reaction.emoji,
      count: reaction.userIds.length,
      mine: currentUserId !== undefined && reaction.userIds.includes(currentUserId),
      people: reaction.userIds.map(person), ids: reaction.userIds,
    })),
  };
}

/** When a chat last moved: its newest message, or being made (BUG-202). */
const listTime = (chat: Conversation) => Date.parse(chat.lastMessageAt ?? chat.createdAt ?? "") || 0;

/** Applies a new message to the cached chat list: newer last-message time, one more unread when someone else sent it (up
 * to the server's cap), list order as the server sorts it. False when the list must be reloaded instead: a system
 * message (rename, members, image), a chat not in the list (new or hidden), or no list yet. */
export function applyNewMessage(queryClient: QueryClient, payload: unknown, currentUserId: string | undefined): boolean {
  const message = (payload as { message?: { conversationId?: string; senderId?: string; kind?: number; sentAt?: string;
    preview?: string | null; card?: boolean; senderName?: string | null } } | null)?.message;
  if (!message?.conversationId || !message.sentAt || message.kind !== MessageKind.Text) return false;
  // A fetch of the list already running would overwrite an in-place change with older data: reload instead.
  if (queryClient.isFetching({ queryKey: chatsKey, exact: true }) > 0) return false;
  const list = queryClient.getQueryData<Conversation[]>(chatsKey);
  if (!list || !list.some((chat) => chat.id === message.conversationId)) return false;
  const next = list.map((chat) => chat.id !== message.conversationId ? chat : {
    ...chat,
    // Compared as times: the server trims trailing zeros of fractions, so the strings do not sort reliably.
    lastMessageAt: !chat.lastMessageAt || Date.parse(chat.lastMessageAt) < Date.parse(message.sentAt!) ? message.sentAt! : chat.lastMessageAt,
    unreadCount: message.senderId === currentUserId ? chat.unreadCount : Math.min(MAX_UNREAD, chat.unreadCount + 1),
    // The list's preview (T-359) comes with the notice.
    ...(typeof message.preview === "string" ? { lastSenderId: message.senderId ?? null, lastSenderName: message.senderName ?? null, lastPreview: message.preview,
      lastCard: message.card === true } : {}),
  });
  // Server order: pinned first by their order, then by latest message, newest first.
  next.sort((a, b) => (a.pinnedOrder === null) !== (b.pinnedOrder === null) ? (a.pinnedOrder === null ? 1 : -1)
    : a.pinnedOrder !== null && b.pinnedOrder !== null && a.pinnedOrder !== b.pinnedOrder ? a.pinnedOrder - b.pinnedOrder
    : listTime(b) - listTime(a));
  queryClient.setQueryData(chatsKey, next);
  return true;
}

/**
 * An edited or deleted message that is the newest in its chat (T-359): an edit takes its new preview; a delete asks for the list
 * again, which finds the message before it. Older messages leave the list alone.
 */
export function applyChangedNewest(queryClient: QueryClient, payload: unknown): "applied" | "reload" | "none" {
  const message = (payload as { message?: { conversationId?: string; sentAt?: string; kind?: number; isDeleted?: boolean; preview?: string | null; card?: boolean } } | null)?.message;
  if (!message?.conversationId || !message.sentAt || message.kind !== MessageKind.Text) return "none";
  const list = queryClient.getQueryData<Conversation[]>(chatsKey);
  const chat = list?.find((item) => item.id === message.conversationId);
  if (!list || !chat?.lastMessageAt || Date.parse(chat.lastMessageAt) !== Date.parse(message.sentAt)) return "none";
  if (message.isDeleted || typeof message.preview !== "string") return "reload";
  queryClient.setQueryData(chatsKey, list.map((item) => item === chat ? { ...item, lastPreview: message.preview, lastCard: message.card === true } : item));
  return "applied";
}

function typingConversation(payload: unknown): string | null {
  if (typeof payload !== "object" || payload === null || !("conversationId" in payload)) return null;
  const { conversationId } = payload as { conversationId: unknown };
  return typeof conversationId === "string" ? conversationId : null;
}

function typingUser(payload: unknown): string | null {
  if (typeof payload !== "object" || payload === null || !("userId" in payload)) return null;
  const { userId } = payload as { userId: unknown };
  return typeof userId === "string" ? userId : null;
}

function escapeDraft(text: string): string {
  const element = document.createElement("p");
  element.textContent = text;
  return element.outerHTML;
}

/** The combined view's "Teams and channels" (T-015): each team with its channels; a channel opens in its team. */
type MyTeam = Awaited<ReturnType<typeof api.teams>>[number];
type ChannelMove = (teamId: string, channelId: string, sectionId: string | null) => void;
/** Opens a channel in the chat pane (combined layout, T-015). */
type ChannelOpen = (teamId: string, channelId: string) => void;
const ChannelPane = lazy(() => import("../teams/TeamsPage"));

/** The "Teams and channels" block of the chat list (T-015); channels filed in a section of the user's show there instead (T-014). */
export function TeamsAndChannels({ teams, sections = [], onMove, onOpen, openId }: { teams: MyTeam[]; sections?: ChatSection[]; onMove?: ChannelMove;
  onOpen?: ChannelOpen; openId?: string | null }) {
  const { t, i18n } = useTranslation();
  const filed = new Set(sections.flatMap((section) => section.conversationIds));
  // "List options" → "Channels only": channel names without their teams in one list; a name several teams share (such as
  // General) keeps its team (support.microsoft.com, explore-the-new-chat-and-channels-experience, read 2026-12-07). Kept per device.
  const [channelsOnly, setChannelsOnly] = useState(() => localStorage.getItem("bc.channelsOnly") === "true");
  const toggle = () => setChannelsOnly((on) => { localStorage.setItem("bc.channelsOnly", String(!on)); return !on; });
  const [byRecent, setByRecent] = useState(() => localStorage.getItem("bc.channelsByRecent") === "true");
  const previews = useListPreviews();
  const toggleRecent = () => setByRecent((on) => { localStorage.setItem("bc.channelsByRecent", String(!on)); return !on; });
  const active = teams.filter((team) => !team.archived);
  const flat = active.flatMap((team) => team.channels.filter((channel) => !filed.has(channel.id)).map((channel) => ({ team, channel })))
    .sort((a, b) => (byRecent ? (b.channel.lastActivityAt ?? "").localeCompare(a.channel.lastActivityAt ?? "") : 0)
      || a.channel.name.localeCompare(b.channel.name, i18n.language) || a.team.name.localeCompare(b.team.name, i18n.language));
  const shared = (name: string) => flat.filter((entry) => entry.channel.name.toLocaleLowerCase() === name.toLocaleLowerCase()).length > 1;
  return <div className="bc-chat-custom-section" role="group" aria-label={t("chat.teamsAndChannels")}>
    <div className="bc-chat-section-label">{t("chat.teamsAndChannels")}
      <button type="button" className="bc-chat-more" aria-pressed={channelsOnly} onClick={toggle}>{t("chat.channelsOnly")}</button>
      {channelsOnly && <button type="button" className="bc-chat-more" aria-pressed={byRecent} onClick={toggleRecent}>{t("chat.channelsByRecent")}</button>}
      <button type="button" className="bc-chat-more" aria-pressed={previews} onClick={() => toggleListPreviews(previews)}>{t("chat.listPreviews")}</button></div>
    {channelsOnly ? flat.map(({ team, channel }) => <ChannelEntry key={channel.id} team={team} channel={channel} sections={sections} onMove={onMove}
      onOpen={onOpen} open={openId === channel.id} showTeam={shared(channel.name)} />)
    : active.map((team) => <div key={team.id} className="bc-chat-team">
      <span className="bc-chat-section-label">{team.name}</span>
      {team.channels.filter((channel) => !filed.has(channel.id)).map((channel) =>
        <ChannelEntry key={channel.id} team={team} channel={channel} sections={sections} onMove={onMove} onOpen={onOpen} open={openId === channel.id} />)}
    </div>)}
  </div>;
}

/** One channel in the chat list: opens it; its menu files it in a section or takes it out ("Move to", T-014). */
export function ChannelEntry({ team, channel, sections, onMove, onOpen, open = false, showTeam = false }: { team: MyTeam; channel: MyTeam["channels"][number]; sections: ChatSection[];
  onMove?: ChannelMove; onOpen?: ChannelOpen; open?: boolean; showTeam?: boolean }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [menu, setMenu] = useState(false);
  const previews = useListPreviews();
  const current = sections.find((section) => section.conversationIds.includes(channel.id));
  const move = (sectionId: string | null) => { setMenu(false); onMove?.(team.id, channel.id, sectionId); };
  return <div className="bc-chat-conversation-row" draggable={onMove ? true : undefined}
    onDragStart={onMove ? (event) => { event.dataTransfer.effectAllowed = "move"; event.dataTransfer.setData(CHANNEL_DRAG, `${team.id}:${channel.id}`); } : undefined}>
    <button type="button" className="bc-chat-conversation" aria-label={t("chat.openChannel", { channel: channel.name, team: team.name })} aria-current={open || undefined}
      onClick={() => onOpen ? onOpen(channel.hostTeamId ?? team.id, channel.id) : navigate(`/teams?team=${team.id}&channel=${channel.id}`)}>
      <span className="bc-chat-conversation-copy"><strong># {channel.name}</strong>{/* The team names a channel in my own section when previews are on; a name several teams share always keeps it (T-504). */}
        {((current && previews) || showTeam) && <span>{team.name}</span>}</span>
      {/* A meeting going on in one of its posts (T-326). */}
      {channel.meetingLive && <span className="bc-channel-live" role="img" aria-label={t("teams.meetingLive")}><VideoCameraOutlined aria-hidden="true" /></span>}</button>
    {onMove && sections.length > 0 && <button type="button" className="bc-chat-more" aria-label={t("chat.channelOptions", { channel: channel.name })} aria-haspopup="menu"
      aria-expanded={menu} onClick={() => setMenu((open) => !open)}><MoreOutlined aria-hidden="true" /></button>}
    {menu && <div className="bc-chat-menu" role="menu">
      {sections.filter((section) => section.id !== current?.id).map((section) => <button key={section.id} type="button" role="menuitem" onClick={() => move(section.id)}>
        {t("chat.sections.moveTo", { name: section.name })}</button>)}
      {current && <button type="button" role="menuitem" onClick={() => move(null)}>{t("chat.sections.removeFrom")}</button>}
    </div>}
  </div>;
}
