import { useState } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ChatDetailsPane } from "../src/modules/chat/ChatDetailsPane";
import { NewChatPane } from "../src/modules/chat/NewChatPane";
import { PersonCardProvider } from "../src/presence/PersonCard";

// The profile card with sample data (T-344): nothing is sent anywhere.
const previewPeople = { load: async (userId: string) => ({ userId, displayName: "Minh Trần", email: "minh@acme.test", isGuest: false, department: "Kỹ thuật",
  jobTitle: "Kỹ sư phần mềm", managers: [{ userId: "hoa", displayName: "Hoa Lê", jobTitle: "Trưởng nhóm" }, { userId: "chi", displayName: "Chi Phạm", jobTitle: "Giám đốc" }],
  directReports: [{ userId: "an", displayName: "An Nguyễn", jobTitle: "Thực tập sinh" }] }), chat: () => undefined, call: () => undefined };
import { ChatWorkspace, type ChatMessageView, type ChatTab, type ConversationSummary, type ListAction } from "../src/modules/chat/ChatWorkspace";
import { FilesPanel, type SharedFileView } from "../src/modules/chat/FilesPanel";
import { LinksPanel } from "../src/modules/chat/LinksPanel";

// Sample links for the Links tab (T-345).
const sampleLinks = [
  { url: "https://tailieu.example.test/ke-hoach/quy-1?ban=2", messageId: "plan", author: "Minh", when: "09:12" },
  { url: "https://intranet.example.test/huong-dan", messageId: "answer", author: "Bạn", when: "Hôm qua" },
];
import { foldText } from "../src/modules/chat/searchHighlight";

// Names only: the preview fetches nothing, so these files cannot be opened.
const sampleFiles: SharedFileView[] = [
  { fileId: "f1", name: "ke-hoach-quy.pdf", size: 240_000, contentType: "application/pdf", inline: true, author: "Minh", when: "Hôm qua" },
  { fileId: "f2", name: "so-lieu.xlsx", size: 52_000, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", inline: false, author: "Bạn", when: "Hôm nay" },
];

const initialConversations: ConversationSummary[] = [
  { id: "notes", title: "Ghi chú cá nhân", subtitle: "Không gian riêng của bạn", pinned: true },
  { id: "launch", title: "Nhóm ra mắt", subtitle: "Minh: Mình gửi kế hoạch tuần sau nhé.", unread: true, pinned: true },
  { id: "review", title: "Họp rà soát tuần", meeting: true, muted: true },
  { id: "design", title: "Thiết kế giao diện", subtitle: "Lan: Bản mới đã lên." },
];

// A local, explicitly labelled visual prototype; it is not part of the production bundle. Every action changes local
// sample data only and nothing is sent to a server.
// The chat details pane (T-749) with sample data seeded, so nothing is fetched.
const detailsQueries = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } });
detailsQueries.setQueryData(["chat", "notes", "pinned"], { message: { id: "plan", sequence: 2, senderId: "minh", bodyText: "Kế hoạch quý 1 ở đây nhé" }, pinnedBy: "minh", pinnedAt: "" });
detailsQueries.setQueryData(["chat", "notes", "details-files"], [{ fileId: "f1", name: "ke-hoach-quy-1.xlsx", size: 1, contentType: "", inline: false, messageId: "plan", sequence: 2, sentBy: "minh", sentAt: "2026-12-18T02:00:00Z" }]);
detailsQueries.setQueryData(["chat", "notes", "details-links"], [{ url: "https://tailieu.example.test/ke-hoach/quy-1?ban=2", messageId: "plan", sequence: 2, conversationId: "notes", sentBy: "minh", sentAt: "2026-12-19T02:00:00Z" }]);
const detailsPeople = ["Minh Trần", "Hoa Lê", "Chi Phạm", "An Nguyễn", "Bạn"].map((displayName, i) => ({ userId: `p${i}`, displayName, email: null, role: 0, isGuest: false }));

export function ChatPreview({ messages, onMessage }: { messages: ChatMessageView[]; onMessage: (message: ChatMessageView) => void }) {
  const [conversations, setConversations] = useState(initialConversations);
  const [changes, setChanges] = useState<Record<string, Partial<ChatMessageView>>>({});
  const [pinnedId, setPinnedId] = useState<string | null>(null);
  const [replyingTo, setReplyingTo] = useState<string | null>(null);
  const [tab, setTab] = useState<ChatTab>("chat");
  const [scheduled, setScheduled] = useState<{ id: string; text: string; sendAt: string }[]>([]);
  const [searchQuery, setSearchQuery] = useState<string | null>(null);
  const [searchFiles, setSearchFiles] = useState(false);
  const [focusId, setFocusId] = useState<string | null>(null);
  const when = (iso: string) => new Date(iso).toLocaleString("vi-VN", { dateStyle: "short", timeStyle: "short" });
  const [details, setDetails] = useState(false);
  const [startingChat, setStartingChat] = useState(() => new URLSearchParams(window.location.search).get("new") === "1");
  const views = messages.map((message) => ({ ...message, ...changes[message.id] }));
  const change = (id: string, patch: Partial<ChatMessageView>) => setChanges((current) => ({ ...current, [id]: { ...current[id], ...patch } }));
  const find = (id: string | null) => views.find((message) => message.id === id);
  const pinned = find(pinnedId);
  const reply = find(replyingTo);
  // Search the sample messages like the server: text and file names, no case or accents, newest first.
  const needle = foldText((searchQuery ?? "").trim());
  const searchResults = views.filter((message) => !message.deleted && !message.system && (!searchFiles || (message.files?.length ?? 0) > 0)
    && (needle.length === 0 ? searchFiles : foldText([message.text, ...(message.files ?? [])].join(" ")).includes(needle)))
    .reverse().map((message, index) => ({ id: message.id, sequence: index, author: message.author, text: message.text, when: "Hôm nay", files: message.files }));

  const react = (id: string, emoji: string, present: boolean) => {
    const reactions = find(id)?.reactions ?? [];
    const others = reactions.filter((reaction) => reaction.emoji !== emoji);
    change(id, { reactions: present ? [...others, { emoji, count: 1, mine: true, people: ["Bạn"] }] : others });
  };
  const listAction = (id: string, action: ListAction) => setConversations((current) => current
    .filter((conversation) => action !== "hide" || conversation.id !== id)
    .map((conversation) => conversation.id !== id ? conversation : {
      ...conversation,
      pinned: action === "pin" ? true : action === "unpin" ? false : conversation.pinned,
      muted: action === "mute" ? true : action === "unmute" ? false : conversation.muted,
      unread: action === "markUnread" ? true : conversation.unread,
    }));

  return <PersonCardProvider actions={previewPeople}><ChatWorkspace conversations={conversations} selectedId="notes" messages={views} firstUnreadId={views[1]?.id ?? null} previewHint="Chỉ xem thử · Ctrl+Enter để gửi"
    sections={[{ id: "project", name: "Dự án", conversationIds: ["design"] }]}
    findPeopleToShare={async () => [{ userId: "00000000-0000-7000-8000-000000000002", displayName: "Hoa Lê", email: "hoa@acme.test", isGuest: false }]}
    detailsOpen={details} onToggleDetails={() => setDetails((open) => !open)}
    threadPanel={details ? <QueryClientProvider client={detailsQueries}><ChatDetailsPane conversationId="notes" members={detailsPeople}
      onClose={() => setDetails(false)} onSeeShared={() => setDetails(false)} onJump={() => undefined} /></QueryClientProvider> : undefined}
    // ?new=1 (T-451): "New chat", as a window opened with Ctrl+Shift+N shows it.
    newChatPane={startingChat ? <NewChatPane search={async () => [{ userId: "00000000-0000-7000-8000-000000000001", displayName: "Minh", email: "minh@acme.test", isGuest: false }]}
      findExisting={async () => null} onOpen={async () => setStartingChat(false)} onStart={async () => setStartingChat(false)} allowOutside onClose={() => setStartingChat(false)} /> : undefined}
    mentionItems={[{ id: "everyone", label: "Mọi người" }, { id: "00000000-0000-7000-8000-000000000001", label: "Minh" }]}
    onSend={({ text, html, files }) => {
      onMessage({ id: crypto.randomUUID(), author: "Bạn", text, html: html || undefined, files: files.map((file) => file.name), own: true,
        quote: reply ? { author: reply.author, text: reply.text, deleted: false } : undefined });
      setReplyingTo(null);
    }}
    onEdit={(id, text, html, importance) => change(id, { text, html, edited: true, importance: importance === 1 ? "important" : undefined })}
    onDelete={(id) => change(id, { deleted: true })}
    onRestore={(id) => change(id, { deleted: false })}
    onReact={react}
    onReply={setReplyingTo}
    onPin={setPinnedId}
    onUnpin={() => setPinnedId(null)}
    onReport={() => new Promise((resolve) => setTimeout(resolve, 300))}
    onListAction={listAction}
    tab={tab}
    onTabChange={setTab}
    tabContent={tab === "links" ? <LinksPanel loading={false} onShowMessage={() => setTab("chat")} links={sampleLinks} />
      : <FilesPanel photos={tab === "photos"} loading={false} files={tab === "photos" ? [] : sampleFiles} />}
    scheduled={scheduled.map((item) => ({ ...item, when: when(item.sendAt), failed: false }))}
    onSchedule={({ text }, sendAt) => setScheduled((current) => [...current, { id: crypto.randomUUID(), text, sendAt: sendAt.toISOString() }])}
    onUpdateScheduled={async (id, text, sendAt) => setScheduled((current) => current.map((item) => item.id === id ? { ...item, text, sendAt: sendAt.toISOString() } : item))}
    onCancelScheduled={(id) => setScheduled((current) => current.filter((item) => item.id !== id))}
    onForward={(chosen, _target, note) => {
      // Sample data has one open chat, so the copy shows up here; a real client sends it to the chosen chat.
      const copies = chosen.map(({ messageId }) => find(messageId)).filter((message): message is ChatMessageView => Boolean(message));
      onMessage({ id: crypto.randomUUID(), author: "Bạn", text: note, files: [], attachments: copies.flatMap((copy) => copy.attachments ?? []), own: true,
        forwarded: copies.map((copy) => ({ author: copy.author, text: copy.text })) });
    }}
    onMovePinned={(id, direction) => setConversations((current) => {
      const pins = current.filter((conversation) => conversation.pinned).map((conversation) => conversation.id);
      const at = pins.indexOf(id);
      const to = at + direction;
      if (at < 0 || to < 0 || to >= pins.length) return current;
      [pins[at], pins[to]] = [pins[to]!, pins[at]!];
      return [...pins.map((pin) => current.find((conversation) => conversation.id === pin)!), ...current.filter((conversation) => !conversation.pinned)];
    })}
    onReorderPinned={(ids) => setConversations((current) => [
      ...ids.map((id) => current.find((conversation) => conversation.id === id)!),
      ...current.filter((conversation) => !ids.includes(conversation.id)),
    ])}
    pinnedMessage={pinned ? { author: pinned.author, text: pinned.text } : null}
    replyingTo={reply ? { author: reply.author, text: reply.text } : null}
    onCancelReply={() => setReplyingTo(null)}
    search={searchQuery === null ? null : { query: searchQuery, results: searchResults, loading: false, hasAttachment: searchFiles }}
    onSearchChange={(query) => { setSearchQuery(query); if (query === null) setSearchFiles(false); }}
    onSearchFilesChange={setSearchFiles}
    onJumpTo={(_sequence, id) => setFocusId(id)}
    focusMessageId={focusId} /></PersonCardProvider>;
}
