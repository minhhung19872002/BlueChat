import { MessageOutlined, MutedOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { conversationImageUrl } from "../../api/tus";

/** The chat's image when a group chat has one, otherwise the generic chat mark. A muted chat shows the muted mark in its
 * place, as Microsoft describes for group chat images (docs/doi-chieu-teams.md T-004). */
export function ChatAvatar({ conversationId, imageVersion, muted = false }: { conversationId: string; imageVersion?: string | null; muted?: boolean }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    setUrl(null);
    if (!imageVersion || muted) return;
    let live = true;
    let created: string | null = null;
    conversationImageUrl(conversationId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [conversationId, imageVersion, muted]);
  return <span className="bc-chat-avatar">{muted ? <MutedOutlined aria-hidden="true" /> : url ? <img src={url} alt="" /> : <MessageOutlined aria-hidden="true" />}</span>;
}
