import { useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { TFunction } from "i18next";
import { api } from "../../api/client";
import { ConversationType, Importance, MessageKind, type Draft, type ChatMessage, type MessagePage, type SystemEvent, type UserEvent } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import { useSession } from "../../store/session";
import { ChatWorkspace, type ChatMessageView, type ConversationSummary, type ListAction } from "./ChatWorkspace";

const chatsKey = ["chats"] as const;
const LINK = /https?:\/\//i;
const messageKey = (conversationId: string) => ["chat", conversationId, "messages"] as const;

export default function ChatPage() {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const currentUserId = useSession((state) => state.me?.userId);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [typingConversationId, setTypingConversationId] = useState<string | null>(null);
  const [replyingTo, setReplyingTo] = useState<string | null>(null);
  const [showSaved, setShowSaved] = useState(false);
  const [urgentAlert, setUrgentAlert] = useState<{ conversationId: string; text: string } | null>(null);
  const typingTimeout = useRef<number>();
  const self = useQuery({ queryKey: ["chat", "self"], queryFn: api.selfConversation, staleTime: Infinity });
  const drafts = useQuery({ queryKey: ["chat", "drafts"], queryFn: api.drafts, enabled: self.isSuccess });
  const chats = useQuery({ queryKey: chatsKey, queryFn: api.conversations, enabled: self.isSuccess });
  const members = useQuery({ queryKey: ["chat", selectedId ?? "none", "members"], queryFn: () => api.members(selectedId!), enabled: selectedId !== null });
  const scheduled = useQuery({ queryKey: ["chat", selectedId ?? "none", "scheduled"], queryFn: () => api.scheduled(selectedId!), enabled: selectedId !== null });
  const receipts = useQuery({ queryKey: ["chat", selectedId ?? "none", "receipts"], queryFn: () => api.receipts(selectedId!), enabled: selectedId !== null });
  const pinned = useQuery({ queryKey: ["chat", selectedId ?? "none", "pinned"], queryFn: () => api.pinnedMessage(selectedId!), enabled: selectedId !== null });
  const saved = useQuery({ queryKey: ["chat", "saved"], queryFn: api.savedMessages, enabled: showSaved });
  const messages = useQuery({ queryKey: messageKey(selectedId ?? "none"), queryFn: () => api.messages(selectedId!), enabled: selectedId !== null });

  const conversations = useMemo<ConversationSummary[]>(() => (chats.data ?? []).map((conversation) => ({
    id: conversation.id,
    title: conversation.id === self.data?.id ? t("chat.self") : conversation.title ?? t("chat.conversation"),
    subtitle: conversation.unreadCount > 0 ? t("chat.unread", { count: conversation.unreadCount }) : undefined,
    readOnlyNotice: conversation.hasLeft ? t("chat.left") : undefined,
    pinned: conversation.pinnedOrder !== null,
    muted: conversation.mutedUntil !== null && new Date(conversation.mutedUntil) > new Date(),
    unread: conversation.unreadCount > 0 || conversation.markedUnread,
    meeting: conversation.type === ConversationType.Meeting,
  })), [chats.data, self.data?.id, t]);
  const names = useMemo(() => new Map((members.data ?? []).map((member) => [member.userId, member.displayName])), [members.data]);
  const seenUpTo = receipts.data?.available ? receipts.data.seenUpTo ?? 0 : null;
  // Previews load lazily per message that contains a web link; the server caches pages for a day.
  const linked = useMemo(() => (messages.data?.messages ?? []).filter((message) => !message.isDeleted && LINK.test(message.bodyText)), [messages.data?.messages]);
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
  const messageViews = useMemo<ChatMessageView[]>(() => (messages.data?.messages ?? [])
    .map((message) => ({ ...toMessageView(message, currentUserId, t, seenUpTo, names), preview: previewById.get(message.id) ?? undefined })),
  // previewKey stands for previewById, which is rebuilt on every render.
  [currentUserId, messages.data?.messages, names, seenUpTo, t, previewKey]);

  const conversationTitleRef = useRef<(id: string) => string>(() => "");
  const titles = useMemo(() => new Map(conversations.map((conversation) => [conversation.id, conversation.title])), [conversations]);
  conversationTitleRef.current = (id: string) => titles.get(id) ?? t("chat.conversation");
  const person = useCallback((userId: string) => userId === currentUserId ? t("chat.you") : names.get(userId) ?? userId, [currentUserId, names, t]);
  const mentionItems = useMemo(() => [
    { id: "everyone", label: t("chat.everyone") },
    ...(members.data ?? []).filter((member) => member.userId !== currentUserId).map((member) => ({ id: member.userId, label: member.displayName })),
  ], [currentUserId, members.data, t]);
  const replyMessage = messages.data?.messages.find((message) => message.id === replyingTo);
  const pinnedView = pinned.data ? { author: person(pinned.data.message.senderId), text: pinned.data.message.isDeleted ? t("chat.deleted") : pinned.data.message.bodyText } : null;
  const savedViews = useMemo(() => showSaved ? (saved.data ?? []).map((item) => ({
    id: item.message.id,
    conversationId: item.conversationId,
    conversationTitle: titles.get(item.conversationId) ?? t("chat.conversation"),
    author: person(item.message.senderId),
    text: item.message.bodyText,
    deleted: item.message.isDeleted,
  })) : null, [person, saved.data, showSaved, t, titles]);

  useEffect(() => setReplyingTo(null), [selectedId]);
  useEffect(() => setUrgentAlert((current) => current?.conversationId === selectedId ? null : current), [selectedId]);
  const draft = drafts.data?.find((item) => item.conversationId === selectedId) ?? null;
  const saveDraft = useCallback((text: string, importance: number, html: string) => {
    if (!selectedId) return;
    void api.saveDraft(selectedId, text, replyingTo, importance, html).catch(() => undefined);
  }, [replyingTo, selectedId]);

  useEffect(() => {
    if (selectedId && conversations.some((conversation) => conversation.id === selectedId)) return;
    setSelectedId(conversations[0]?.id ?? null);
  }, [conversations, selectedId]);

  useEffect(() => {
    const unsubscribe = onEvent((event: UserEvent) => {
      if (event.type === "chat.list.changed") void queryClient.invalidateQueries({ queryKey: chatsKey });
      if (event.type === "chat.scheduled.sent" || event.type === "chat.scheduled.failed") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "scheduled"] });
      if (event.type === "chat.draft.changed") void queryClient.invalidateQueries({ queryKey: ["chat", "drafts"] });
      if (event.type === "chat.urgent.reminder") {
        const conversationId = typingConversation(event.payload);
        if (conversationId) setUrgentAlert({ conversationId, text: t("chat.urgentFrom", { author: conversationTitleRef.current(conversationId) }) });
      }
      if (event.type === "chat.read") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "receipts"] });
      if (event.type === "chat.pin.changed") void queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "pinned"] });
      if (event.type === "chat.message.created" || event.type === "chat.message.updated") {
        void queryClient.invalidateQueries({ queryKey: chatsKey });
        if (selectedId) void queryClient.invalidateQueries({ queryKey: messageKey(selectedId) });
      }
      if (event.type === "chat.typing" && event.userId !== currentUserId) {
        const conversationId = typingConversation(event.payload);
        if (!conversationId) return;
        setTypingConversationId(conversationId);
        if (typingTimeout.current) window.clearTimeout(typingTimeout.current);
        typingTimeout.current = window.setTimeout(() => setTypingConversationId((current) => current === conversationId ? null : current), 4_000);
      }
    });
    return () => {
      unsubscribe();
      if (typingTimeout.current) window.clearTimeout(typingTimeout.current);
    };
  }, [currentUserId, queryClient, selectedId]);

  useEffect(() => {
    const lastSequence = messages.data?.lastSequence;
    if (!selectedId || !lastSequence) return;
    void api.markConversationRead(selectedId, lastSequence)
      .then(() => queryClient.invalidateQueries({ queryKey: chatsKey }))
      .catch(() => undefined);
  }, [messages.data?.lastSequence, queryClient, selectedId]);

  const send = useCallback(async ({ text, html, importance }: { text: string; html: string; importance: number }) => {
    if (!selectedId) return;
    const sent = await api.sendMessage(selectedId, crypto.randomUUID(), text,
      { ...(replyingTo ? { replyToMessageId: replyingTo } : {}), ...(importance ? { importance } : {}), ...(html ? { html } : {}) });
    queryClient.setQueryData<Draft[]>(["chat", "drafts"], (current) => current?.filter((item) => item.conversationId !== selectedId));
    setReplyingTo(null);
    queryClient.setQueryData<MessagePage>(messageKey(selectedId), (current) => {
      if (!current || current.messages.some((message) => message.id === sent.id)) return current;
      return { ...current, messages: [...current.messages, sent], lastSequence: sent.sequence };
    });
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient, replyingTo, selectedId]);

  /** Replaces the cached copy of a message with the server's answer, unless the cache already holds a newer change. */
  const applyChange = useCallback((changed: ChatMessage) => {
    queryClient.setQueryData<MessagePage>(messageKey(changed.conversationId), (current) => current && {
      ...current,
      messages: current.messages.map((message) => message.id === changed.id && message.changeSequence <= changed.changeSequence ? changed : message),
    });
  }, [queryClient]);
  const edit = useCallback(async (id: string, text: string, html: string) => {
    if (selectedId) applyChange(await api.editMessage(selectedId, id, text, html));
  }, [applyChange, selectedId]);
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
  const forward = useCallback(async (id: string, targetId: string) => {
    if (!selectedId) return;
    await api.sendMessage(targetId, crypto.randomUUID(), "", { forward: [{ conversationId: selectedId, messageId: id }] });
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient, selectedId]);

  const formatWhen = useCallback((iso: string) => new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(iso)), [i18n.language]);
  const scheduledViews = useMemo(() => (scheduled.data ?? []).map((item) => ({ id: item.id, text: item.text, when: formatWhen(item.sendAt), failed: item.status === 2 })),
    [formatWhen, scheduled.data]);
  const schedule = useCallback(async ({ text, html, importance }: { text: string; html: string; importance: number }, sendAt: Date) => {
    if (!selectedId) return;
    await api.schedule(selectedId, text, sendAt.toISOString(), importance, replyingTo, html);
    setReplyingTo(null);
    await api.saveDraft(selectedId, "", null, 0).catch(() => undefined);
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId, "scheduled"] });
  }, [queryClient, replyingTo, selectedId]);
  const cancelScheduled = useCallback(async (id: string) => {
    await api.cancelScheduled(id);
    await queryClient.invalidateQueries({ queryKey: ["chat", selectedId ?? "none", "scheduled"] });
  }, [queryClient, selectedId]);

  const listAction = useCallback(async (id: string, action: ListAction) => {
    await api.listAction(id, action);
    await queryClient.invalidateQueries({ queryKey: chatsKey });
  }, [queryClient]);

  const notifyTyping = useCallback(async () => {
    if (selectedId) await api.notifyTyping(selectedId);
  }, [selectedId]);

  return <ChatWorkspace conversations={conversations} selectedId={selectedId} messages={messageViews} onSelect={setSelectedId}
    onSend={send} onTyping={notifyTyping} onEdit={edit} onDelete={remove} onRestore={restore} onReact={react} onListAction={listAction}
    onReply={setReplyingTo} onPin={(id) => pin(id)} onUnpin={() => pin(null)} onSave={saveMessage} onForward={forward}
    pinnedMessage={pinnedView} replyingTo={replyMessage ? { author: person(replyMessage.senderId), text: replyMessage.bodyText } : null}
    onCancelReply={() => setReplyingTo(null)} draft={draft ? { html: draft.html ?? escapeDraft(draft.text), importance: draft.importance } : null} draftsReady={!drafts.isLoading} mentionItems={mentionItems} onDraftChange={saveDraft} urgentAlert={urgentAlert}
    scheduled={scheduledViews} onSchedule={schedule} onCancelScheduled={cancelScheduled}
    saved={savedViews} onToggleSaved={() => setShowSaved((open) => !open)} onUnsave={unsave} attachmentsEnabled={false} typingText={typingConversationId === selectedId ? t("chat.typing") : undefined}
    loading={self.isLoading || chats.isLoading || messages.isLoading} />;
}

type Translate = TFunction;

/** seenUpTo is null when read receipts do not apply to this chat; own messages then carry no status. */
/** names maps member ids to display names; anyone not in it (people who left) is shown by id. */
export function toMessageView(message: ChatMessage, currentUserId: string | undefined, t: Translate, seenUpTo: number | null = null,
  names: ReadonlyMap<string, string> = new Map()): ChatMessageView {
  const own = message.senderId === currentUserId;
  const person = (userId: string) => userId === currentUserId ? t("chat.you") : names.get(userId) ?? userId;
  if (message.kind === MessageKind.System && message.event) {
    return { id: message.id, author: "", text: systemText(message.event, person, t), files: [], own, system: true };
  }

  return {
    id: message.id,
    author: person(message.senderId),
    text: message.bodyText,
    html: message.bodyHtml || undefined,
    files: [],
    own,
    edited: message.editedAt !== null,
    importance: message.importance === Importance.Urgent ? "urgent" : message.importance === Importance.Important ? "important" : undefined,
    status: own && seenUpTo !== null && !message.isDeleted ? (message.sequence <= seenUpTo ? "seen" : "sent") : undefined,
    quote: message.replyTo ? { author: person(message.replyTo.senderId), text: message.replyTo.preview, deleted: message.replyTo.isDeleted } : undefined,
    forwarded: message.forwarded?.map((copy) => ({ author: person(copy.senderId), text: copy.bodyText })),
    deleted: message.isDeleted,
    reactions: message.reactions.map((reaction) => ({
      emoji: reaction.emoji,
      count: reaction.userIds.length,
      mine: currentUserId !== undefined && reaction.userIds.includes(currentUserId),
    })),
  };
}

function systemText(event: SystemEvent, person: (userId: string) => string, t: Translate): string {
  const values = { actor: person(event.actorId), people: event.userIds.map(person).join(", "), title: event.title ?? "" };
  switch (event.type) {
    case "members.added": return t("chat.system.membersAdded", values);
    case "member.removed": return t("chat.system.memberRemoved", values);
    case "member.left": return t("chat.system.memberLeft", values);
    case "conversation.renamed": return t("chat.system.renamed", values);
  }
}

function typingConversation(payload: unknown): string | null {
  if (typeof payload !== "object" || payload === null || !("conversationId" in payload)) return null;
  const { conversationId } = payload as { conversationId: unknown };
  return typeof conversationId === "string" ? conversationId : null;
}

function escapeDraft(text: string): string {
  const element = document.createElement("p");
  element.textContent = text;
  return element.outerHTML;
}
