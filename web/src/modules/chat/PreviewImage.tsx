import { useEffect, useState } from "react";
import { linkPreviewImageUrl } from "../../api/tus";

/** The linked page's image, loaded from BlueChat's copy; nothing is shown until (and unless) it loads. */
export function PreviewImage({ conversationId, messageId }: { conversationId: string; messageId: string }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    let created: string | null = null;
    linkPreviewImageUrl(conversationId, messageId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [conversationId, messageId]);
  // Decorative: the title and site name next to it say what the link is.
  return url ? <img className="bc-link-preview-image" src={url} alt="" loading="lazy" /> : null;
}
