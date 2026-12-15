import { MessageOutlined, MutedOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { conversationImageUrl } from "../../api/tus";
import { useSession } from "../../store/session";

/** The chat's image when a group chat has one, otherwise the generic chat mark. A muted chat shows the muted mark in its
 * place, as Microsoft describes for group chat images (docs/doi-chieu-teams.md T-004). */
export function ChatAvatar({ conversationId, imageVersion, muted = false }: { conversationId: string; imageVersion?: string | null; muted?: boolean }) {
  const [url, setUrl] = useState<string | null>(null);
  // Group chat images, as my messaging policy allows (T-632).
  const allowed = useSession((s) => s.me?.groupChatImages) !== false;
  useEffect(() => {
    setUrl(null);
    if (!imageVersion || muted || !allowed) return;
    let live = true;
    let created: string | null = null;
    conversationImageUrl(conversationId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [conversationId, imageVersion, muted, allowed]);
  return <span className="bc-chat-avatar">{muted ? <MutedOutlined aria-hidden="true" /> : url ? <img src={url} alt="" /> : <MessageOutlined aria-hidden="true" />}</span>;
}
