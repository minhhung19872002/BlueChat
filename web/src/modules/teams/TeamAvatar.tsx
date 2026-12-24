import {
  BookOutlined, BulbOutlined, CameraOutlined, CoffeeOutlined, ExperimentOutlined, FireOutlined, GlobalOutlined, HeartOutlined,
  RocketOutlined, StarOutlined, TeamOutlined, ToolOutlined, TrophyOutlined,
} from "@ant-design/icons";
import { initials, toneOf } from "../../initials";
import { useEffect, useState, type ReactNode } from "react";
import { teamImageUrl } from "../../api/tus";

/** BlueChat's own team avatars (T-064, "Select an avatar"): a mark on a colour of its own, numbered from 1 as the API keeps them. */
export const TEAM_AVATARS: ReactNode[] = [
  <RocketOutlined />, <BulbOutlined />, <ExperimentOutlined />, <BookOutlined />, <TrophyOutlined />, <HeartOutlined />,
  <StarOutlined />, <CoffeeOutlined />, <GlobalOutlined />, <ToolOutlined />, <CameraOutlined />, <FireOutlined />,
];

/** The avatar number in an image key such as "avatar:7"; null for an uploaded image or none. */
export function avatarOf(imageKey?: string | null): number | null {
  const match = /^avatar:(\d+)$/.exec(imageKey ?? "");
  const number = match ? Number(match[1]) : NaN;
  return number >= 1 && number <= TEAM_AVATARS.length ? number : null;
}

/** One of the built-in avatars, drawn. */
export function BuiltInAvatar({ number }: { number: number }) {
  return <span className={`bc-team-avatar bc-team-avatar-${number}`} aria-hidden="true">{TEAM_AVATARS[number - 1]}</span>;
}

/** The team's image when it has one (uploaded or a built-in avatar), otherwise the generic team mark (T-064). */
export function TeamAvatar({ teamId, imageKey, name }: { teamId: string; imageKey?: string | null; name?: string }) {
  const avatar = avatarOf(imageKey);
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    setUrl(null);
    if (!imageKey || avatar) return;
    let live = true;
    let created: string | null = null;
    teamImageUrl(teamId).then((objectUrl) => {
      created = objectUrl;
      if (live) setUrl(objectUrl); else URL.revokeObjectURL(objectUrl);
    }).catch(() => undefined);
    return () => { live = false; if (created) URL.revokeObjectURL(created); };
  }, [teamId, imageKey, avatar]);
  if (avatar) return <BuiltInAvatar number={avatar} />;
  // Without a picture a team goes by its letters in a tone of its own (T-953).
  if (!url && name?.trim()) return <span className="bc-team-avatar is-letters" data-tone={toneOf(teamId)} aria-hidden="true">{initials(name)}</span>;
  return <span className="bc-team-avatar">{url ? <img src={url} alt="" /> : <TeamOutlined aria-hidden="true" />}</span>;
}
