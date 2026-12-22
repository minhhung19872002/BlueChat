import { Importance } from "../api/types";
import { notification } from "antd";
import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { useLocation, useNavigate } from "react-router-dom";
import { chatMessageNotice, latestActivity } from "../api/activityBadge";
import { onEvent } from "../realtime/gateway";
import { useSession } from "../store/session";
import { playChime } from "./chime";
import { api } from "../api/client";
import { ApiError } from "../api/errors";
import { inDesktopApp, notifyHost, onHost } from "../desktop/bridge";
import { useActiveCall } from "../media/activeCall";
import { mutedAll, quietInCall } from "./quietInCall";
import { presenceApi } from "../api/presence";
import { doNotDisturb } from "../presence/myPresence";

const TEXT_KEYS: Record<number, string> = {
  0: "mention", 1: "teamMention", 2: "channelMention", 3: "tagMention", 4: "everyoneMention", 5: "reply", 6: "reaction", 7: "addedToTeam", 8: "madeTeamOwner", 9: "newPost", 10: "threadReply",
  11: "missedCall", 12: "meetingInvite", 13: "teamJoinRequest", 14: "appNotification", 15: "reminder",
};

/** T-094: while BlueChat is open, new activity shows as a notification in the app (not on the Activity page itself),
 * with a sound when the person keeps it on. Quiet time (T-095) concerns pushes only: in the app it still shows. */
export function InAppNotifications() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const location = useLocation();
  const sound = useSession((state) => state.settings.notificationSound ?? true);
  // Urgent messages may sound on their own (T-571).
  const urgentSound = useSession((state) => state.settings.urgentSound ?? true);
  const sounds = useSession((state) => state.settings.notificationSounds);
  // With previews off (T-358) a notification says who and where, not what.
  const showText = useSession((state) => state.settings.notificationPreview ?? true);
  const me = useSession((state) => state.me?.userId ?? null);
  // My own status, for Do not disturb (T-891): read once, and again when it changed (on another device, or by sharing my screen).
  useEffect(() => {
    if (!me) return;
    const read = () => { void presenceApi.me().catch(() => undefined); };
    read();
    return onEvent((event) => {
      if ((event.type === "presence.changed" || event.type === "presence.stale") && (event.payload as { userId?: string } | null)?.userId === me) read();
    });
  }, [me]);
  // A new chat message while the person is elsewhere in BlueChat (not on Chat, where the list shows it).
  useEffect(() => onEvent((event) => {
    // On Chat the list shows it; the desktop app still hears of it, for when its window is hidden (docs/00 D69).
    const onChat = location.pathname.startsWith("/chat");
    if (event.type !== "chat.message.created" || !me || (onChat && !inDesktopApp())) return;
    const payload = event.payload as { conversationId: string; message: { sequence: number; senderId: string; kind: number; isDeleted: boolean; importance?: number } };
    if (payload.message.senderId === me || payload.message.kind !== 0 || payload.message.isDeleted) return;
    // The chat of the call the person is in shows in the call itself; a pop-up there would only cover the call's controls (BUG-112).
    if (payload.conversationId === useActiveCall.getState().conversationId || quietInCall() || mutedAll() || doNotDisturb(payload.message.senderId)) return;
    void chatMessageNotice(payload.conversationId, payload.message.sequence, payload.message.senderId, me).then((notice) => {
      // Mentions come through the activity feed's own notification.
      if (!notice || notice.mentionsMe) return;
      const path = `/chat?c=${payload.conversationId}&s=${payload.message.sequence}`;
      const text = showText ? notice.text : t("notify.newMessage");
      notifyHost(notice.sender || t("notify.newMessage"), text, path, payload.conversationId);
      if (onChat) return;
      const urgent = payload.message.importance === Importance.Urgent;
      if (sound || (urgentSound && urgent)) playChime(urgent ? sounds?.urgent : sounds?.messages);
      const key = `${payload.conversationId}:${payload.message.sequence}`;
      notification.open({
        key, message: notice.sender || t("notify.newMessage"), description: text.length > 140 ? `${text.slice(0, 140)}…` : text,
        onClick: () => { notification.destroy(key); navigate(path); },
      });
    });
  }), [location.pathname, me, navigate, showText, sound, sounds, t, urgentSound]);
  // An answer written in the desktop app's notification (T-902); one that cannot be sent comes back with its words.
  useEffect(() => onHost((message) => {
    if (message.type !== "reply") return;
    api.sendMessage(message.chat, crypto.randomUUID(), message.body).catch((error: unknown) => {
      const title = t("notify.replyFailed");
      const reason = error instanceof ApiError && error.title ? `${error.title} ` : "";
      const path = `/chat?c=${message.chat}`;
      notifyHost(title, reason + message.body, path);
      notification.error({ message: title, description: reason + message.body, duration: 0, onClick: () => navigate(path) });
    });
  }), [navigate, t]);
  // An urgent message still unread rings again with every reminder (T-032); on Chat its warning bar shows it, elsewhere a pop-up.
  useEffect(() => onEvent((event) => {
    if (event.type !== "chat.urgent.reminder") return;
    const payload = event.payload as { conversationId?: string; messageId?: string } | undefined;
    if (!payload?.conversationId || mutedAll() || doNotDisturb()) return;
    if (sound || urgentSound) playChime(sounds?.urgent);
    if (location.pathname.startsWith("/chat")) return;
    const key = `urgent:${payload.messageId ?? payload.conversationId}`;
    notification.open({
      key, message: t("notify.urgentReminder"),
      onClick: () => { notification.destroy(key); navigate(`/chat?c=${payload.conversationId}`); },
    });
  }), [location.pathname, navigate, sound, sounds, t, urgentSound]);
  // A message reminder that came due (T-046), as a banner when the person keeps banners on for reminders; the feed entry, if any, is quiet.
  useEffect(() => onEvent((event) => {
    if (event.type !== "reminder.due") return;
    const payload = event.payload as { messageId: string; conversationId: string; teamId?: string | null; channelId?: string | null; preview?: string; banner?: boolean };
    if (!payload?.messageId || payload.banner === false || quietInCall() || mutedAll() || doNotDisturb()) return;
    if (sound) playChime(sounds?.activity);
    const path = payload.teamId && payload.channelId
      ? `/teams?team=${payload.teamId}&channel=${payload.channelId}&post=${payload.conversationId}`
      : `/chat?c=${payload.conversationId}&m=${payload.messageId}`;
    const preview = showText ? payload.preview ?? "" : "";
    notifyHost(t("notify.reminderDue"), preview, path);
    const key = `reminder:${payload.messageId}`;
    notification.open({
      key, message: t("notify.reminderDue"), description: preview,
      onClick: () => { notification.destroy(key); navigate(path); },
    });
  }), [navigate, showText, sound, sounds, t]);
  useEffect(() => onEvent((event) => {
    if (event.type !== "activity.new" || location.pathname.startsWith("/activity")) return;
    const payload = event.payload as { id?: string; banner?: boolean } | undefined;
    // A channel set to "Activity" only stays in the feed: no pop-up.
    if (!payload?.id || payload.banner === false) return;
    void latestActivity(payload.id).then((entry) => {
      if (!entry) return;
      // A reply in the thread of the channel meeting the person is in shows in the call's chat; a pop-up would cover its controls (BUG-121).
      const inCall = useActiveCall.getState().conversationId;
      if (inCall && (entry.postId === inCall || entry.conversationId === inCall)) return;
      // Muted during calls: a missed call still shows (calls come through).
      if (quietInCall() && entry.kind !== 11) return;
      // All muted (T-572): only calls and meetings still come.
      if (mutedAll() && ![11, 12, 16, 18, 19, 20].includes(entry.kind)) return;
      if (doNotDisturb(entry.actorId)) return;
      if (sound) playChime(sounds?.activity);
      const title = t(`activity.text.${TEXT_KEYS[entry.kind] ?? "other"}`, { name: entry.actorName ?? t("posts.someone"), place: entry.place ?? "", emoji: entry.detail ?? "",
        title: entry.detail ?? "" });
      const description = [entry.place, showText ? entry.preview : null].filter(Boolean).join(" — ");
      // A mention in a chat opens there and is answered in the app's notification (T-903); a channel's opens the feed.
      const chat = [0, 4].includes(entry.kind) && !entry.teamId && !entry.postId ? entry.conversationId : null;
      notifyHost(title, description, chat ? `/chat?c=${chat}${entry.messageId ? `&m=${entry.messageId}` : ""}` : "/activity", chat ?? undefined);
      notification.open({
        key: entry.id,
        message: title,
        description,
        onClick: () => { notification.destroy(entry.id); navigate("/activity"); },
      });
    }).catch(() => undefined);
  }), [location.pathname, navigate, showText, sound, sounds, t]);
  return null;
}
