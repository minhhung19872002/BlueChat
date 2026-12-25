import { CalendarOutlined, MessageOutlined, MutedOutlined, TeamOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { conversationImageUrl } from "../../api/tus";
import { initials, toneOf } from "../../initials";
import { PersonPhoto } from "../../presence/PersonPhoto";
import { useSession } from "../../store/session";

/** The chat's image when a group chat has one, otherwise what the chat is (T-950): the other person's photo (T-968) or initials in a tone of their own, or the
 * mark of a group, a meeting or any other chat. A muted chat shows the muted mark in its
 * place, as Microsoft describes for group chat images (docs/doi-chieu-teams.md T-004). */
export function ChatAvatar({ conversationId, imageVersion, muted = false, person, kind }: { conversationId: string; imageVersion?: string | null; muted?: boolean;
  /** The other person of a one-on-one chat. */
  person?: { id: string; name: string }; kind?: "group" | "meeting" }) {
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
  const Mark = kind === "group" ? TeamOutlined : kind === "meeting" ? CalendarOutlined : MessageOutlined;
  const named = person && !muted && !url;
  return <span className="bc-chat-avatar" data-tone={named ? toneOf(person.id) : undefined}>{muted ? <MutedOutlined aria-hidden="true" /> : url ? <img src={url} alt="" /> : person ? <PersonPhoto userId={person.id}><span aria-hidden="true">{initials(person.name)}</span></PersonPhoto> : <Mark aria-hidden="true" />}</span>;
}
