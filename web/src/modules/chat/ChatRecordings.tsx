import { VideoCameraOutlined, AudioOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";
import { request } from "../../api/client";
import { callDuration } from "../../media/duration";

interface ChatRecording { id: string; startedAt: string; durationMs: number; audioOnly: boolean; expiresAt: string | null; startedByName: string | null }

/**
 * The chat's recordings at the top of its Files tab (T-889; Microsoft Support "Play, share, and download meeting recordings in Microsoft
 * Teams", read 2026-12-21: "you can access the recording through the Files or Shared tabs in the chat"): only those I may watch, newest first.
 */
export function ChatRecordings({ conversationId }: { conversationId: string }) {
  const { t, i18n } = useTranslation();
  const list = useQuery({ queryKey: ["chat", conversationId, "recordings"],
    queryFn: () => request<ChatRecording[]>("GET", `/api/v1/chats/${conversationId}/recordings`), retry: false });
  const items = list.data ?? [];
  if (items.length === 0) return null;
  const date = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const day = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium" });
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
