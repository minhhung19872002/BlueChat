import { ChatWorkspace, type ChatMessageView } from "../src/modules/chat/ChatWorkspace";

const conversations = [{ id: "notes", title: "Ghi chú cá nhân", subtitle: "Không gian riêng của bạn" }];

// A local, explicitly labelled visual prototype; it is not part of the production bundle.
export function ChatPreview({ messages, onMessage }: { messages: ChatMessageView[]; onMessage: (message: ChatMessageView) => void }) {
  return <ChatWorkspace conversations={conversations} selectedId="notes" messages={messages} previewHint="Chỉ xem thử · Ctrl+Enter để gửi" onSend={({ text, files }) => onMessage({ id: crypto.randomUUID(), author: "Bạn", text, files: files.map((file) => file.name), own: true })} />;
}
