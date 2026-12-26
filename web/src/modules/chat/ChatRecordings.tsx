import { VideoCameraOutlined, AudioOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";
import { dateFormat } from "../../format";
import { request } from "../../api/client";
import { callDuration } from "../../media/duration";

interface ChatRecording { id: string; startedAt: string; durationMs: number; audioOnly: boolean; expiresAt: string | null; startedByName: string | null }

/**
 * The chat's recordings at the top of its Files tab (T-889; Microsoft Support "Play, share, and download meeting recordings in Microsoft
 * Teams", read 2026-12-21: "you can access the recording through the Files or Shared tabs in the chat"): only those I may watch, newest first.
 * A channel's Files tab too (T-890), with `channel`.
 */
export function ChatRecordings({ conversationId, channel }: { conversationId?: string; channel?: { teamId: string; channelId: string } }) {
  const { t, i18n } = useTranslation();
  const url = channel ? `/api/v1/teams/${channel.teamId}/channels/${channel.channelId}/recordings` : `/api/v1/chats/${conversationId}/recordings`;
  const list = useQuery({ queryKey: ["recordings-list", url], queryFn: () => request<ChatRecording[]>("GET", url), retry: false });
  const items = list.data ?? [];
  if (items.length === 0) return null;
  const date = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const day = dateFormat(i18n.language, { dateStyle: "medium" });
  return <section className="bc-chat-recordings" aria-label={t("recording.inChat")}>
    <h3>{t("recording.inChat")}</h3>
    <ul>{items.map((r) => <li key={r.id}>
      {r.audioOnly ? <AudioOutlined aria-hidden="true" /> : <VideoCameraOutlined aria-hidden="true" />}
      <Link to={`/recordings/${r.id}`}>{t("recording.fromDate", { date: date.format(new Date(r.startedAt)) })}</Link>
      <span className="bc-attachment-size">{callDuration(Math.round(r.durationMs / 1000))}
        {r.startedByName && <> · {r.startedByName}</>}
        {r.audioOnly && <> · {t("recording.audioOnly")}</>}
        {r.expiresAt && <> · {t("recording.expiresOn", { date: day.format(new Date(r.expiresAt)) })}</>}</span>
    </li>)}</ul>
  </section>;
}
