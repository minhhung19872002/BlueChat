import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import type { MessagePlace } from "../../api/types";
import { formatDateTime, formatMessageTime } from "../../format";
import { useSession } from "../../store/session";

export interface MessageSource { conversationId: string; messageId: string; sentAt: string }

export function placePath(place: MessagePlace): string {
  if (place.teamId && place.channelId) {
    return `/teams?team=${place.teamId}&channel=${place.channelId}&post=${place.conversationId}${place.sequence > 1 ? `&reply=${place.messageId}` : ""}`;
  }
  return `/chat?c=${place.conversationId}&s=${place.sequence}&m=${place.messageId}`;
}

/**
 * When a forwarded message was first sent; selecting it opens the original (T-980; Microsoft Support "Forward messages in Microsoft Teams", read
 * 2026-12-27: "Select the timestamp to open the original chat or channel message."; "If you don’t have permission, you’ll see a message indicating
 * that the content isn’t available."). The server says where it is, and only to those who may read it there.
 */
export function SourceTime({ source }: { source: MessageSource }) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const settings = { timeZone: useSession((state) => state.settings?.timeZone ?? null), hourCycle: useSession((state) => state.settings?.hourCycle ?? null) };
  const [state, setState] = useState<"idle" | "opening" | "gone" | "failed">("idle");
  const date = new Date(source.sentAt);
  if (Number.isNaN(date.getTime())) return null;
  const open = async () => {
    setState("opening");
    // The API client is loaded with the page; only a message list on its own (the preview, the tests) goes without it.
    const [{ api }, { ApiError }] = await Promise.all([import("../../api/client"), import("../../api/errors")]);
    try {
      const place = await api.messagePlace(source.conversationId, source.messageId);
      setState("idle");
      navigate(placePath(place));
    } catch (error) {
      setState(error instanceof ApiError && error.status === 404 ? "gone" : "failed");
    }
  };
  return <><button type="button" className="bc-chat-source" disabled={state === "opening"} title={t("chat.openOriginal", { time: formatDateTime(date, i18n.language, settings) })}
    onClick={() => void open()}><time dateTime={source.sentAt}>{formatMessageTime(date, i18n.language, settings)}</time></button>
    {(state === "gone" || state === "failed") && <span role="status"> {t(state === "gone" ? "chat.originalGone" : "chat.originalFailed")}</span>}</>;
}
