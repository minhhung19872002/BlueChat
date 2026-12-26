import { Importance } from "../api/types";
import { notification } from "antd";
import { useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { useLocation, useNavigate } from "react-router-dom";
import { chatMessageNotice, latestActivity } from "../api/activityBadge";
import { activityTarget } from "../api/activityTarget";
import { activityText, isNoteMention } from "../api/activityText";
import { onEvent } from "../realtime/gateway";
import { useSession } from "../store/session";
import { notifySound } from "./notifySound";
import { api } from "../api/client";
import { ACTIVITY_BADGE_REFRESH } from "../layout/ActivityBadge";
import { ApiError } from "../api/errors";
import { inDesktopApp, notifyHost, onHost } from "../desktop/bridge";
import { windowsQuiet } from "../desktop/windowsQuiet";
import { useActiveCall } from "../media/activeCall";
import { mutedAll, quietInCall } from "./quietInCall";
import { presenceApi } from "../api/presence";
import { doNotDisturb } from "../presence/myPresence";

/** Marks an entry of the feed read and has the badge look again. */
const readEntry = (id: string) => api.activityRead(id, true).then(() => window.dispatchEvent(new Event(ACTIVITY_BADGE_REFRESH))).catch(() => undefined);

/** What a channel notification can be answered for: mentions of me, my team, the channel or my tag, replies, new posts. */
const ANSWERED_IN_CHANNEL = new Set([0, 1, 2, 3, 5, 9, 10]);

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
  // The channel posts named to the desktop app, by their conversation: where an answer written in its notification goes (T-906).
  const posts = useRef(new Map<string, { team: string; channel: string }>());
  // My own status, for Do not disturb (T-891): read once, and again when it changed (on another device, or by sharing my screen).
  useEffect(() => {
    if (!me) return;
    const read = () => { void presenceApi.me().catch(() => undefined); };
    read();
    return onEvent((event) => {
      if ((event.type === "presence.changed" || event.type === "presence.stale") && (event.payload as { userId?: string } | null)?.userId === me) read();
    });
  }, [me]);
  // Asks the desktop app early, so the first sound already knows (T-909).
  useEffect(() => { windowsQuiet(); }, []);
  // A new chat message while the person is elsewhere in BlueChat (not on Chat, where the list shows it).
  useEffect(() => onEvent((event) => {
    // On Chat the list shows it; the desktop app still hears of it, for when its window is hidden (docs/00 D69).
    const onChat = location.pathname.startsWith("/chat");
    if (event.type !== "chat.message.created" || !me || (onChat && !inDesktopApp())) return;
    const payload = event.payload as { conversationId: string; inChannel?: boolean; message: { sequence: number; senderId: string; kind: number; isDeleted: boolean; importance?: number } };
    // Channel posts and replies come through the activity feed.
    if (payload.inChannel || payload.message.senderId === me || payload.message.kind !== 0 || payload.message.isDeleted) return;
    // The chat of the call the person is in shows in the call itself; a pop-up there would only cover the call's controls (BUG-112).
    // Urgent messages still come during a call with notifications off (T-501).
    const urgent = payload.message.importance === Importance.Urgent;
    if (payload.conversationId === useActiveCall.getState().conversationId || (quietInCall() && !urgent) || mutedAll() || doNotDisturb(payload.message.senderId)) return;
    void chatMessageNotice(payload.conversationId, payload.message.sequence, payload.message.senderId, me).then((notice) => {
      // Mentions come through the activity feed's own notification.
      if (!notice || notice.mentionsMe) return;
      const path = `/chat?c=${payload.conversationId}&s=${payload.message.sequence}`;
      const text = showText ? notice.text : t("notify.newMessage");
      const title = [notice.sender || t("notify.newMessage"), notice.place].filter(Boolean).join(" · ");
      notifyHost(title, text, path, payload.conversationId);
      if (onChat) return;
      if (sound || (urgentSound && urgent)) notifySound(urgent ? sounds?.urgent : sounds?.messages);
      const key = `${payload.conversationId}:${payload.message.sequence}`;
      notification.open({
        key, message: title, description: text.length > 140 ? `${text.slice(0, 140)}…` : text,
        onClick: () => { notification.destroy(key); navigate(path); },
      });
    });
  }), [location.pathname, me, navigate, showText, sound, sounds, t, urgentSound]);
  // Opened from its notification, an entry of the feed is read, as when it is opened there (T-906).
  const opened = useRef(new Map<string, string>());
  useEffect(() => onHost((message) => {
    const id = message.type === "navigate" ? opened.current.get(message.path) : undefined;
    if (id) void readEntry(id);
  }), []);
  // An answer written in the desktop app's notification (T-902); one that cannot be sent comes back with its words.
  useEffect(() => onHost((message) => {
    if (message.type !== "reply") return;
    const post = posts.current.get(message.chat);
    const sent = post ? api.replyToPost(post.team, post.channel, message.chat, crypto.randomUUID(), message.body) : api.sendMessage(message.chat, crypto.randomUUID(), message.body);
    sent.catch((error: unknown) => {
      const title = t("notify.replyFailed");
      const reason = error instanceof ApiError && error.title ? `${error.title} ` : "";
      const path = post ? `/teams?team=${post.team}&channel=${post.channel}&post=${message.chat}` : `/chat?c=${message.chat}`;
      notifyHost(title, reason + message.body, path);
      notification.error({ message: title, description: reason + message.body, duration: 0, onClick: () => navigate(path) });
    });
  }), [navigate, t]);
  // An urgent message still unread rings again with every reminder (T-032); on Chat its warning bar shows it, elsewhere a pop-up.
  useEffect(() => onEvent((event) => {
    if (event.type !== "chat.urgent.reminder") return;
    const payload = event.payload as { conversationId?: string; messageId?: string } | undefined;
    if (!payload?.conversationId || mutedAll() || doNotDisturb()) return;
    if (sound || urgentSound) notifySound(sounds?.urgent);
    if (location.pathname.startsWith("/chat")) return;
    const key = `urgent:${payload.messageId ?? payload.conversationId}`;
    notification.open({
      key, message: t("notify.urgentReminder"),
      onClick: () => { notification.destroy(key); navigate(`/chat?c=${payload.conversationId}`); },
    });
  }), [location.pathname, navigate, sound, sounds, t, urgentSound]);
  // A scheduled message that could not be sent (BUG-241): told wherever the person is, or it stays unnoticed in its chat.
  useEffect(() => onEvent((event) => {
    if (event.type !== "chat.scheduled.failed") return;
    const payload = event.payload as { id?: string; conversationId?: string; text?: string; teamId?: string | null; channelId?: string | null } | undefined;
    if (!payload?.conversationId) return;
    // In a channel (T-986): the page says why above the posts, or above the teams when the channel is no longer the person's to read.
    const inChannel = Boolean(payload.teamId && payload.channelId);
    const body = [showText && payload.text ? `“${payload.text}”` : "", t(inChannel ? "notify.scheduledPostFailedBody" : "notify.scheduledFailedBody")].filter(Boolean).join(" ");
    const path = inChannel ? `/teams?team=${payload.teamId}&channel=${payload.channelId}` : `/chat?c=${payload.conversationId}`;
    const key = `scheduled:${payload.id ?? payload.conversationId}`;
    notifyHost(t(inChannel ? "notify.scheduledPostFailed" : "notify.scheduledFailed"), body, path);
    notification.error({
      key, message: t(inChannel ? "notify.scheduledPostFailed" : "notify.scheduledFailed"), description: body, duration: 0,
      onClick: () => { notification.destroy(key); navigate(path); },
    });
  }), [navigate, showText, t]);
  // A message reminder that came due (T-046), as a banner when the person keeps banners on for reminders; the feed entry, if any, is quiet.
  useEffect(() => onEvent((event) => {
    if (event.type !== "reminder.due") return;
    const payload = event.payload as { messageId: string; conversationId: string; teamId?: string | null; channelId?: string | null; preview?: string; banner?: boolean };
    if (!payload?.messageId || payload.banner === false || quietInCall() || mutedAll() || doNotDisturb()) return;
    if (sound) notifySound(sounds?.activity);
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
      if (sound) notifySound(sounds?.activity);
      const text = activityText(entry);
      const title = t(text.key, { name: entry.actorName ?? t("posts.someone"), ...text.values });
      const description = [entry.place, showText ? entry.preview : null].filter(Boolean).join(" — ");
      // It opens where it happened; a mention in a chat (T-903), or a post, reply or mention in a channel (T-906), can be answered in the
      // app's notification.
      const target = activityTarget(entry) ?? "/activity";
      const inChannel = ANSWERED_IN_CHANNEL.has(entry.kind) && entry.teamId && entry.channelId && entry.postId ? entry.postId : null;
      opened.current.set(target, entry.id);
      if (inChannel) posts.current.set(inChannel, { team: entry.teamId!, channel: entry.channelId! });
      const chat = [0, 4].includes(entry.kind) && !isNoteMention(entry) && !entry.teamId && !entry.postId ? entry.conversationId : null;
      notifyHost(title, description, target, inChannel ?? chat ?? undefined);
      notification.open({
        key: entry.id,
        message: title,
        description,
        onClick: () => { notification.destroy(entry.id); navigate(target); void readEntry(entry.id); },
      });
    }).catch(() => undefined);
  }), [location.pathname, navigate, showText, sound, sounds, t]);
  return null;
}
