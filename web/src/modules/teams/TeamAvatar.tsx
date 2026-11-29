import { TeamOutlined } from "@ant-design/icons";
import { useEffect, useState } from "react";
import { teamImageUrl } from "../../api/tus";

/** The team's image when it has one, otherwise the generic team mark (T-064). */
export function TeamAvatar({ teamId, imageKey }: { teamId: string; imageKey?: string | null }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    setUrl(null);
    if (!imageKey) return;
    let live = true;
    let created: string | null = null;
    teamImageUrl(teamId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [teamId, imageKey]);
  return <span className="bc-team-avatar">{url ? <img src={url} alt="" /> : <TeamOutlined aria-hidden="true" />}</span>;
}
