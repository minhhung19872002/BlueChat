import { backInBox } from "../api/backInBox";
import { withMessageId } from "../api/messageId";
import { CloseOutlined, EditOutlined, PaperClipOutlined, RollbackOutlined, SmileOutlined } from "@ant-design/icons";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import { withDlpReason } from "../api/dlp";
import { meetingsApi } from "../api/meetings";
import { pollsApi } from "../api/polls";
import { uploadFile } from "../api/tus";
import type { ChatMessage } from "../api/types";
import { useSession } from "../store/session";
import { AttachmentList } from "../modules/chat/Attachments";
import "../modules/chat/ChatWorkspace.css";
import { PollCard } from "../modules/chat/PollCard";
import { useAppAllowed } from "../modules/apps/appAccess";
import { PollDialog } from "../modules/chat/PollDialog";
import { useQuickReactions } from "../modules/chat/ChatMessageItem";
import { EmojiGlyph } from "../modules/chat/EmojiGlyph";
import { EmojiPicker } from "../modules/chat/EmojiPicker";
import { PollDrafts } from "../modules/chat/PollDrafts";
import { SafeHtml } from "../modules/chat/SafeHtml";
import { trustOf } from "../modules/chat/TrustBadge";
import { dateFormat, localInput } from "../format";
import { onEvent } from "../realtime/gateway";

const PAGE = 30;
/** Files with one message, as in the Chat screen. */
const MAX_FILES = 10;
const LIKE = "👍";
/** How long "is typing" stays after the last sign of it. */
const TYPING_MS = 4000;
/** Only words and line breaks: changed here as plain text without losing a mention, a link or formatting. */
const isPlain = (html: string) => !/<(?!\/?p>|br\s*\/?>)/i.test(html);

/** When a message was sent: the time today, with the day before that. */
function sentTime(sentAt: string, language: string): string {
  const sent = new Date(sentAt);
  if (Number.isNaN(sent.getTime())) return "";
  const today = localInput(sent).slice(0, 10) === localInput(new Date()).slice(0, 10);
  return dateFormat(language, today ? { timeStyle: "short" } : { dateStyle: "short", timeStyle: "short" }).format(sent);
}

interface SideTab { id: string; title: string }
/** The side chats open beside each meeting chat (T-048), kept when the chat panel closes, until the page is left. */
const openSideChats = new Map<string, { tabs: SideTab[]; active: string | null }>();

/**
 * The call's chat beside the call (T-136 "chat trong cuộc gọi"): the newest messages of the chat the call belongs to, new
 * ones as they arrive, and a box to write and send files and pictures from (T-927), answer a message or react to it (T-930). Polls show
 * and are answered here, and those who may run them (T-171) start one; they stay in the chat after the meeting.
 * A channel meeting's chat is its post's thread: it is read and written through the channel (BUG-120).
 * Side chats (T-048; MC1523090, updated 2026-12-02, read 2026-12-13: "start one-to-one or small-group side conversations within the
 * meeting chat window, preserving chat history"; "Users can turn off the side-chat tab experience"): tabs beside the meeting chat with
 * the person's ordinary one-on-one or group chats, which stay in Chat after the meeting.
 */
export function CallChat({ conversationId, meetingId = null, canPoll = false, runsMeeting = false, onClose, people = [], sideChats = true }: {
  conversationId: string; meetingId?: string | null; canPoll?: boolean; onClose: () => void;
  /** Organiser or co-organiser: launches the polls prepared for the meeting (T-171). */
  runsMeeting?: boolean;
  /** The others in the call, for side chats (T-048). */
  people?: { userId: string; displayName: string }[];
  /** Side chats beside the meeting chat; the person may turn them off (T-048). */
  sideChats?: boolean;
}) {
  const { t } = useTranslation();
  // The side chats stay while the meeting's chat is closed and opened again (T-048): kept per meeting chat for this page.
  const [tabs, setTabsNow] = useState<SideTab[]>(() => openSideChats.get(conversationId)?.tabs ?? []);
  const [active, setActiveNow] = useState<string | null>(() => openSideChats.get(conversationId)?.active ?? null);
  const setTabs = (change: (current: SideTab[]) => SideTab[]) => setTabsNow((current) => {
    const next = change(current);
    openSideChats.set(conversationId, { tabs: next, active: openSideChats.get(conversationId)?.active ?? null });
    return next;
  });
  const setActive = (id: string | null) => {
    setActiveNow(id);
    openSideChats.set(conversationId, { tabs: openSideChats.get(conversationId)?.tabs ?? [], active: id });
  };
  const [choosing, setChoosing] = useState(false);
  const open = (tab: { id: string; title: string }) => {
    setTabs((current) => current.some((item) => item.id === tab.id) ? current : [...current, tab]);
    setActive(tab.id);
    setChoosing(false);
  };
  return (
    <aside className="bc-call-chat" aria-label={t("call.chat")}>
      <header>
        <h2>{t("call.chat")}</h2>
        {sideChats && people.length > 0 && <button type="button" aria-expanded={choosing} onClick={() => setChoosing((value) => !value)}>{t("call.sideChatNew")}</button>}
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      {sideChats && tabs.length > 0 && <div className="bc-call-chat-tabs" role="tablist" aria-label={t("call.sideChats")}>
        <button type="button" role="tab" aria-selected={active === null} onClick={() => setActive(null)}>{t("call.meetingChat")}</button>
        {tabs.map((tab) => <span key={tab.id} className="bc-call-chat-tab">
          <button type="button" role="tab" aria-selected={active === tab.id} onClick={() => setActive(tab.id)}>{tab.title}</button>
          <button type="button" aria-label={t("call.sideChatClose", { name: tab.title })} onClick={() => {
            setTabs((current) => current.filter((item) => item.id !== tab.id));
            if (active === tab.id) setActive(null);
          }}><CloseOutlined aria-hidden="true" /></button>
        </span>)}
      </div>}
      {choosing && <SideChatChooser people={people} onOpen={open} onCancel={() => setChoosing(false)} />}
      {active === null
        ? <ChatBody conversationId={conversationId} meetingId={meetingId} canPoll={canPoll} runsMeeting={runsMeeting} />
        : <ChatBody key={active} conversationId={active} />}
    </aside>
  );
}

/** Choosing who a side chat is with: one person opens your one-on-one chat with them, several a new group chat; either stays in Chat. */
function SideChatChooser({ people, onOpen, onCancel }: { people: { userId: string; displayName: string }[];
  onOpen: (tab: { id: string; title: string }) => void; onCancel: () => void }) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState<string[]>([]);
  const [failed, setFailed] = useState(false);
  const [busy, setBusy] = useState(false);
  const start = async () => {
    setBusy(true);
    setFailed(false);
    try {
      const names = people.filter((person) => chosen.includes(person.userId)).map((person) => person.displayName);
      const chat = chosen.length === 1 ? await api.directConversation(chosen[0]!) : await api.groupConversation(names.join(", ").slice(0, 200), chosen);
      onOpen({ id: chat.id, title: chosen.length === 1 ? names[0]! : chat.title || names.join(", ") });
    } catch {
      setFailed(true);
    } finally { setBusy(false); }
  };
  return <fieldset className="bc-call-side-chooser">
    <legend>{t("call.sideChatWith")}</legend>
    {people.map((person) => <label key={person.userId}><input type="checkbox" checked={chosen.includes(person.userId)}
      onChange={(event) => setChosen((current) => event.target.checked ? [...current, person.userId] : current.filter((id) => id !== person.userId))} />
      {person.displayName}</label>)}
    {failed && <p role="alert">{t("call.sideChatFailed")}</p>}
    <button type="button" disabled={chosen.length === 0 || busy} onClick={() => void start()}>{t("call.sideChatStart")}</button>
    <button type="button" onClick={onCancel}>{t("call.sideChatCancel")}</button>
  </fieldset>;
}

/** One chat's newest messages and a box to write: the meeting chat (with its options and polls), or a side chat. */
function ChatBody({ conversationId, meetingId = null, canPoll = false, runsMeeting = false }: {
  conversationId: string; meetingId?: string | null; canPoll?: boolean; runsMeeting?: boolean;
}) {
  // The meeting's "chat" option (T-156): Off locks the box; during the call "only while the meeting is on" stays open.
  const [chatOff, setChatOff] = useState(false);
  useEffect(() => {
    if (!meetingId) return;
    let live = true;
    const load = () => void meetingsApi.options(meetingId).then((o) => { if (live) setChatOff(o.chat === "Off"); }).catch(() => undefined);
    load();
    const off = onEvent((event) => {
      // The event carries the call (BUG-114).
      if (event.type === "call.changed" && (event.payload as { call?: { conversationId?: unknown } } | null)?.call?.conversationId === conversationId) load();
    });
    return () => { live = false; off(); };
  }, [meetingId, conversationId]);
  const [polling, setPolling] = useState(false);
  const pollsAllowed = useAppAllowed("polls");
  const { t, i18n } = useTranslation();
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [names, setNames] = useState<Map<string, string>>(new Map());
  const [text, setText] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  // Sending files: how much of them is up, 0 to 100.
  const [sending, setSending] = useState<number | null>(null);
  const [tooMany, setTooMany] = useState(false);
  const picker = useRef<HTMLInputElement>(null);
  const me = useSession((state) => state.me?.userId);
  // Guests and people of other organisations: their pictures are screened for QR codes, as in Chat (T-496).
  const [untrusted, setUntrusted] = useState<ReadonlySet<string>>(new Set());
  // The message I am answering, and the one I am choosing a reaction for (T-930).
  const [answering, setAnswering] = useState<ChatMessage | null>(null);
  const [reacting, setReacting] = useState<{ id: string; all: boolean } | null>(null);
  const quick = useQuickReactions();
  const box = useRef<HTMLInputElement>(null);
  // My own message being changed, and who is writing now (Microsoft Support "Chat in Microsoft Teams meetings": "see who's typing in real-time").
  const [editing, setEditing] = useState<{ id: string; text: string } | null>(null);
  const canEdit = useSession((state) => state.me?.editSentMessages) !== false;
  const [typist, setTypist] = useState<string | null>(null);
  const typed = useRef(0);
  const [failed, setFailed] = useState(false);
  const newest = useRef(0);
  const list = useRef<HTMLOListElement>(null);
  // undefined while the meeting is read; null for a chat of its own.
  const [thread, setThread] = useState<{ teamId: string; channelId: string } | null | undefined>(meetingId ? undefined : null);
  useEffect(() => {
    if (!meetingId) { setThread(null); return; }
    let live = true;
    void meetingsApi.get(meetingId)
      .then((m) => { if (live) setThread(m.teamId && m.channelId ? { teamId: m.teamId, channelId: m.channelId } : null); })
      .catch(() => { if (live) setThread(null); });
    return () => { live = false; };
  }, [meetingId]);
  const teamId = thread?.teamId ?? null;
  const channelId = thread?.channelId ?? null;

  useEffect(() => {
    if (thread === undefined) return;
    let live = true;
    const merge = (incoming: ChatMessage[]) => setMessages((current) => {
      const byId = new Map(current.map((m) => [m.id, m]));
      for (const m of incoming) byId.set(m.id, m);
      const all = [...byId.values()].sort((a, b) => a.sequence - b.sequence).slice(-PAGE * 2);
      newest.current = Math.max(newest.current, ...all.map((m) => m.sequence));
      return all;
    });
    if (teamId && channelId) {
      const load = () => void api.channelPost(teamId, channelId, conversationId)
        .then((post) => { if (live) merge([post.post, ...post.replies]); }).catch(() => undefined);
      load();
      void api.teamMembers(teamId)
        .then((members) => { if (live) setNames(new Map(members.map((m) => [m.userId, m.displayName]))); }).catch(() => undefined);
      const off = onEvent((event) => {
        if (event.type === "channel.activity" && (event.payload as { postId?: unknown } | null)?.postId === conversationId) load();
      });
      window.addEventListener("bc:connected", load); // what came while not connected (BUG-179)
      return () => { live = false; off(); window.removeEventListener("bc:connected", load); };
    }
    const load = () => void api.messages(conversationId, { before: Number.MAX_SAFE_INTEGER, limit: PAGE })
      .then((page) => { if (live) merge(page.messages); }).catch(() => undefined);
    load();
    window.addEventListener("bc:connected", load);
    void api.members(conversationId)
      .then((members) => {
        if (!live) return;
        setNames(new Map(members.map((m) => [m.userId, m.displayName || t("call.hiddenAttendee")])));
        setUntrusted(new Set(members.filter((m) => trustOf(m)).map((m) => m.userId)));
      }).catch(() => undefined);
    const off = onEvent((event) => {
      const payload = event.payload as { conversationId?: unknown } | null;
      if (event.type === "chat.message.created" && payload?.conversationId === conversationId) {
        void api.messages(conversationId, { after: newest.current, limit: PAGE })
          .then((page) => { if (live) merge(page.messages); }).catch(() => undefined);
      } else if (event.type === "chat.message.updated" && payload?.conversationId === conversationId) {
        load(); // edited, deleted or reacted to
      }
    });
    return () => { live = false; off(); window.removeEventListener("bc:connected", load); };
  }, [conversationId, thread, teamId, channelId]);

  const shown = useMemo(() => messages.filter((m) => m.event === null && !m.isDeleted && (m.poll || m.bodyText.trim() || m.attachments.length > 0)), [messages]);

  // The newest message stays in view, also when a picture arrives or the box below grows, until I scroll up to read (BUG-163).
  const atNewest = useRef(true);
  const lastTop = useRef(0);
  useEffect(() => {
    const box = list.current;
    if (!box) return;
    const follow = () => { if (atNewest.current) box.scrollTop = box.scrollHeight; };
    follow();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(follow);
    observer.observe(box);
    for (const item of box.children) observer.observe(item);
    return () => observer.disconnect();
  }, [shown]);
  const scrolled = () => {
    const box = list.current;
    if (!box) return;
    if (box.scrollHeight - box.scrollTop - box.clientHeight < 24) atNewest.current = true;
    else if (box.scrollTop < lastTop.current) atNewest.current = false;
    lastTop.current = box.scrollTop;
  };

  useEffect(() => {
    let timer: number | undefined;
    const off = onEvent((event) => {
      const payload = event.payload as { conversationId?: unknown; userId?: unknown; message?: { senderId?: unknown } } | null;
      if (payload?.conversationId !== conversationId) return;
      if (event.type === "chat.typing" && typeof payload.userId === "string" && payload.userId !== me) {
        setTypist(payload.userId);
        window.clearTimeout(timer);
        timer = window.setTimeout(() => setTypist(null), TYPING_MS);
      } else if (event.type === "chat.message.created") setTypist((now) => now === payload.message?.senderId ? null : now);
    });
    return () => { off(); window.clearTimeout(timer); };
  }, [conversationId, me]);
  const write = (value: string) => {
    setText(value);
    if (thread !== null || !value.trim() || Date.now() - typed.current < TYPING_MS - 1000) return;
    typed.current = Date.now();
    void api.notifyTyping(conversationId).catch(() => undefined);
  };
  const saveEdit = async (message: ChatMessage) => {
    const body = editing?.text.trim();
    if (!body) return;
    if (body === message.bodyText) { setEditing(null); return; }
    setFailed(false);
    try {
      const changed = await withDlpReason((reason) => teamId && channelId ? api.editPostMessage(teamId, channelId, conversationId, message.id, body, null, reason)
        : api.editMessage(conversationId, message.id, body, undefined, message.importance, reason), (title) => window.prompt(title || t("chat.dlpReason")));
      setMessages((current) => current.map((m) => m.id === changed.id ? changed : m));
      setEditing(null);
    } catch { setFailed(true); }
  };

  const add = (chosen: File[]) => {
    if (chosen.length === 0 || chatOff) return;
    setTooMany(files.length + chosen.length > MAX_FILES);
    setFiles([...files, ...chosen].slice(0, MAX_FILES));
  };
  const send = async () => {
    const body = text.trim();
    // Until the meeting is read it is not known whether this chat is a channel thread.
    if ((!body && files.length === 0) || thread === undefined || sending !== null) return;
    const chosen = files;
    const answered = answering;
    atNewest.current = true;
    setText("");
    setAnswering(null);
    setFiles([]);
    setFailed(false);
    setTooMany(false);
    try {
      const attachmentIds: string[] = [];
      const total = chosen.reduce((sum, file) => sum + file.size, 0);
      let done = 0;
      for (const file of chosen) {
        setSending(total === 0 ? 0 : Math.round((done / total) * 100));
        const before = done;
        attachmentIds.push(await uploadFile(teamId && channelId ? { teamId, channelId } : conversationId, file,
          (progress) => setSending(total === 0 ? 0 : Math.round(((before + progress.sent) / total) * 100))));
        done += file.size;
      }
      await withMessageId([conversationId, body, answered?.id, attachmentIds], (id) => withDlpReason((reason) => teamId && channelId ? api.replyToPost(teamId, channelId, conversationId, id, body, null, reason, false, attachmentIds)
        : api.sendMessage(conversationId, id, body, { ...(answered ? { replyToMessageId: answered.id } : {}), ...(attachmentIds.length ? { attachmentIds } : {}), ...(reason ? { dlpOverrideReason: reason } : {}) }),
      (title) => window.prompt(title || t("chat.dlpReason"))));
    } catch {
      // Back in the box, before anything written there since (BUG-175).
      setText((typed) => body ? backInBox(body, typed) : typed);
      setAnswering((current) => current ?? answered);
      setFiles((current) => [...chosen, ...current].slice(0, MAX_FILES));
      setFailed(true);
    } finally { setSending(null); }
  };

  const react = (message: ChatMessage, emoji: string, on: boolean) => {
    setReacting(null);
    void (teamId && channelId ? api.reactToPostMessage(teamId, channelId, conversationId, message.id, emoji, on) : api.setReaction(conversationId, message.id, emoji, on))
      .then((changed) => setMessages((current) => current.map((m) => m.id === changed.id ? changed : m))).catch(() => setFailed(true));
  };

  return (
    <>
      {canPoll && pollsAllowed && thread === null && <button type="button" className="bc-call-chat-poll" onClick={() => setPolling(true)}>{t("poll.new")}</button>}
      {canPoll && pollsAllowed && meetingId && runsMeeting && <PollDrafts meetingId={meetingId} mode="launch" />}
      <ol ref={list} onScroll={scrolled}>
        {shown.map((m) => (
          <li key={m.id}>
            <div className="bc-call-chat-who"><strong>{m.guestName ?? names.get(m.senderId) ?? ""}</strong>{m.guestName && <> <small>{t("chat.noAccount")}</small></>} <time dateTime={m.sentAt}>{sentTime(m.sentAt, i18n.language)}</time></div>
            {m.replyTo && <blockquote className="bc-chat-quote"><span>{m.replyTo.guestName ?? names.get(m.replyTo.senderId) ?? ""}</span>{m.replyTo.isDeleted ? t("chat.deleted") : m.replyTo.preview}</blockquote>}
            {editing?.id === m.id ? <form className="bc-call-chat-edit" onSubmit={(event) => { event.preventDefault(); void saveEdit(m); }}>
              <input autoFocus aria-label={t("chat.edit")} value={editing.text} maxLength={4000} onChange={(event) => setEditing({ id: m.id, text: event.target.value })}
                onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); setEditing(null); } }} />
              <button type="submit" disabled={!editing.text.trim()}>{t("call.chatEditSave")}</button>
              <button type="button" onClick={() => setEditing(null)}>{t("call.sideChatCancel")}</button>
            </form> : m.poll ? <PollCard poll={m.poll} /> : m.bodyHtml ? <SafeHtml className="bc-message-body" html={m.bodyHtml} />
              : m.bodyText.trim() && <span>{m.bodyText}</span>}
            {m.editedAt && <small>{t("chat.edited")}</small>}
            {m.attachments.length > 0 && <AttachmentList attachments={m.attachments} screenQr={untrusted.has(m.senderId)} />}
            {!m.poll && thread !== undefined && <div className="bc-call-chat-reactions">
              {m.reactions.map((r) => { const mine = me !== undefined && r.userIds.includes(me);
                return <button key={r.emoji} type="button" aria-pressed={mine} aria-label={t("call.chatReaction", { emoji: r.emoji, count: r.userIds.length })}
                  onClick={() => react(m, r.emoji, !mine)}><EmojiGlyph value={r.emoji} /> {r.userIds.length}</button>; })}
              {!m.reactions.some((r) => r.emoji === LIKE) && <button type="button" className="bc-call-chat-like" aria-label={t("call.chatLike", { name: m.guestName ?? names.get(m.senderId) ?? "" })}
                onClick={() => react(m, LIKE, true)}>{LIKE}</button>}
              <button type="button" className="bc-call-chat-like" aria-label={t("call.chatReact", { name: m.guestName ?? names.get(m.senderId) ?? "" })} title={t("chat.addReaction")}
                aria-expanded={reacting?.id === m.id} onClick={() => setReacting(reacting?.id === m.id ? null : { id: m.id, all: false })}><SmileOutlined aria-hidden="true" /></button>
              {thread === null && !chatOff && <button type="button" className="bc-call-chat-like" aria-label={t("call.chatAnswer", { name: m.guestName ?? names.get(m.senderId) ?? "" })} title={t("chat.reply")}
                onClick={() => { setAnswering(m); box.current?.focus(); }}><RollbackOutlined aria-hidden="true" /></button>}
              {canEdit && !chatOff && m.senderId === me && m.bodyText.trim() && isPlain(m.bodyHtml) && <button type="button" className="bc-call-chat-like" aria-label={t("chat.edit")} title={t("chat.edit")}
                onClick={() => setEditing({ id: m.id, text: m.bodyText })}><EditOutlined aria-hidden="true" /></button>}
            </div>}
            {reacting?.id === m.id && <div className="bc-call-chat-reactions" role="group" aria-label={t("chat.addReaction")}>
              {quick.map((emoji) => <button key={emoji} type="button" aria-label={t("chat.reactWith", { emoji })} onClick={() => react(m, emoji, true)}><EmojiGlyph value={emoji} /></button>)}
              <button type="button" aria-expanded={reacting.all} onClick={() => setReacting({ id: m.id, all: !reacting.all })}>{t("chat.moreReactions")}</button>
            </div>}
            {reacting?.id === m.id && reacting.all && <EmojiPicker custom label={t("chat.addReaction")} onClose={() => setReacting({ id: m.id, all: false })} onPick={(emoji) => react(m, emoji, true)} />}
          </li>
        ))}
      </ol>
      {typist && names.get(typist) && <p className="bc-call-chat-typing" role="status">{t("chat.typingName", { name: names.get(typist)! })}</p>}
      {failed && <p role="alert">{t("call.replyFailed")}</p>}
      {chatOff ? <p className="bc-call-chat-off" role="status">{t("call.chatOff")}</p>
        : <form onSubmit={(event) => { event.preventDefault(); void send(); }} onDragOver={(event) => { if (event.dataTransfer.types.includes("Files")) event.preventDefault(); }}
          onDrop={(event) => { if (event.dataTransfer.files.length) { event.preventDefault(); add([...event.dataTransfer.files]); } }}
          onPaste={(event) => { if (event.clipboardData.files.length) { event.preventDefault(); add([...event.clipboardData.files]); } }}>
          {answering && <p className="bc-call-chat-answering"><span>{t("chat.replyingTo", { author: answering.guestName ?? names.get(answering.senderId) ?? "" })}: {answering.bodyText || answering.attachments[0]?.name}</span>
            <button type="button" aria-label={t("call.chatAnswerCancel")} onClick={() => setAnswering(null)}><CloseOutlined aria-hidden="true" /></button></p>}
          {tooMany && <p role="alert">{t("call.chatTooManyFiles", { count: MAX_FILES })}</p>}
          {sending !== null && <p role="status">{t("call.chatSendingFiles", { percent: sending })}</p>}
          {files.length > 0 && <ul className="bc-call-chat-files">{files.map((file, index) => <li key={`${index}:${file.name}`}><span>{file.name}</span>
            <button type="button" aria-label={t("call.chatRemoveFile", { name: file.name })} onClick={() => { setTooMany(false); setFiles(files.filter((_, at) => at !== index)); }}>
              <CloseOutlined aria-hidden="true" /></button></li>)}</ul>}
          <input ref={picker} type="file" multiple hidden aria-hidden="true" tabIndex={-1} onChange={(event) => { add([...(event.target.files ?? [])]); event.target.value = ""; }} />
          <button type="button" aria-label={t("call.chatAttach")} title={t("call.chatAttach")} disabled={sending !== null} onClick={() => picker.current?.click()}>
            <PaperClipOutlined aria-hidden="true" /></button>
          <input ref={box} aria-label={t("call.chatWrite")} placeholder={t("call.chatWrite")} value={text} maxLength={4000}
            onChange={(event) => write(event.target.value)} />
          <button type="submit" disabled={(!text.trim() && files.length === 0) || thread === undefined || sending !== null}>{t("call.replySend")}</button>
        </form>}
      <PollDialog open={polling} onClose={() => setPolling(false)} onCreate={async (poll) => { await pollsApi.createInChat(conversationId, poll); }} />
    </>
  );
}
