import { MessageOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { conversationImageUrl } from "../../api/tus";

/** The chat's image when a group chat has one, otherwise the generic chat mark. */
export function ChatAvatar({ conversationId, imageVersion }: { conversationId: string; imageVersion?: string | null }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    setUrl(null);
    if (!imageVersion) return;
    let live = true;
    let created: string | null = null;
    conversationImageUrl(conversationId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [conversationId, imageVersion]);
  return <span className="bc-chat-avatar">{url ? <img src={url} alt="" /> : <MessageOutlined aria-hidden="true" />}</span>;
}
