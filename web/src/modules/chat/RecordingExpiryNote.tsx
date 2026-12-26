import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { request } from "../../api/client";

interface RecordingState { status: number; expiresAt?: string | null }

/**
 * When a recording in the chat expires (T-887; Microsoft Support "Start, stop, and find meeting recordings in Microsoft Teams", read
 * 2026-12-21: "The message indicating that your recording will expire will persist on the recording in the chat"): the date beside the
 * recording's notice, or that it has expired. Same query as the recording page, so opening it costs nothing more.
 */
export function RecordingExpiryNote({ recordingId }: { recordingId: string }) {
  const { t, i18n } = useTranslation();
  const recording = useQuery({ queryKey: ["recording", recordingId], queryFn: () => request<RecordingState>("GET", `/api/v1/recordings/${recordingId}`),
    retry: false, staleTime: 60_000 });
  const r = recording.data;
  if (!r) return null;
  if (r.status === 4) return <span className="bc-chat-recording-expiry"> · {t("recording.expiredShort")}</span>;
  if (r.status !== 2 || !r.expiresAt) return null;
  return <span className="bc-chat-recording-expiry"> · {t("recording.expiresOn", { date: dateFormat(i18n.language, { dateStyle: "medium" })
    .format(new Date(r.expiresAt)) })}</span>;
}
