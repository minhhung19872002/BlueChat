import { sessionHeaders } from "../auth/auth";
import { config } from "../config";

/** The activity badge count. Kept apart from client.ts so the app shell does not load the whole client. */
export async function activityBadgeCount(): Promise<number> {
  const response = await fetch(`${config().apiUrl}/api/v1/activity/badge`, { headers: sessionHeaders() });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: { count: number } }).data.count;
}

/** One new activity entry, for a notification inside the app; null when it is not (or no longer) in the feed. */
export async function latestActivity(id: string): Promise<{ id: string; kind: number; actorId?: string | null; actorName: string | null; place: string | null; preview: string | null; detail: string | null; postId?: string | null; teamId?: string | null; messageId?: string | null; conversationId?: string | null } | null> {
  const response = await fetch(`${config().apiUrl}/api/v1/activity?limit=10`, { headers: sessionHeaders() });
  if (!response.ok) throw new Error(`http_${response.status}`);
  const entries = ((await response.json()) as { data: { id: string; kind: number; actorId?: string | null; actorName: string | null; place: string | null; preview: string | null; detail: string | null; postId?: string | null; teamId?: string | null; messageId?: string | null; conversationId?: string | null }[] }).data;
  return entries.find((entry) => entry.id === id) ?? null;
}

/** Chats with something unread (T-092): unread messages or marked unread, muted chats aside, hidden ones too. */
export async function unreadChatCount(now = new Date()): Promise<number> {
  const chats = await getJson<{ unreadCount: number; markedUnread: boolean; mutedUntil: string | null }[]>("/api/v1/chats?includeHidden=true");
  return chats.filter((chat) => (chat.unreadCount > 0 || chat.markedUnread) && !(chat.mutedUntil && new Date(chat.mutedUntil) > now)).length;
}

/** The Teams app's badge (T-092): channels with an unread personal or tag mention, and unread followed threads. */
export async function teamsBadgeCount(): Promise<number> {
  return (await getJson<{ count: number }>("/api/v1/activity/teams-badge")).count;
}

/** The name of the window event that asks the Teams badge to look again (after a channel was opened and read). */
export const TEAMS_BADGE_REFRESH = "bc:teams-badge";

/** Opening a channel clears its count: its unread mentions and followed-thread replies are read. */
export async function markChannelActivityRead(channelId: string): Promise<void> {
  const response = await fetch(`${config().apiUrl}/api/v1/activity/channels/${channelId}/read`, { method: "POST", headers: sessionHeaders() });
  if (!response.ok) throw new Error(`http_${response.status}`);
  window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
}

/** Every channel read at once (T-319): unread mentions and followed-thread replies in all channels. */
export async function markAllChannelActivityRead(): Promise<void> {
  const response = await fetch(`${config().apiUrl}/api/v1/activity/channels/read-all`, { method: "POST", headers: sessionHeaders() });
  if (!response.ok) throw new Error(`http_${response.status}`);
  window.dispatchEvent(new Event(TEAMS_BADGE_REFRESH));
}

async function getJson<T>(path: string): Promise<T> {
  const response = await fetch(`${config().apiUrl}${path}`, { headers: sessionHeaders() });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: T }).data;
}

/** A new chat message and who sent it, for a notification inside the app; null for channel posts (the chat API refuses
 * them) or when it cannot be read. */
export async function chatMessageNotice(conversationId: string, sequence: number, senderId: string, me: string)
  : Promise<{ sender: string; text: string; mentionsMe: boolean } | null> {
  try {
    const page = await getJson<{ messages: { sequence: number; bodyText: string; mentions: { kind: string; userId: string | null }[] }[] }>(
      `/api/v1/chats/${conversationId}/messages?afterSequence=${sequence - 1}&limit=1`);
    const message = page.messages.find((item) => item.sequence === sequence);
    if (!message) return null;
    // A muted chat does not pop up, as it does not push.
    const chats = await getJson<{ id: string; mutedUntil: string | null }[]>("/api/v1/chats?includeHidden=true");
    const muted = chats.find((chat) => chat.id === conversationId)?.mutedUntil;
    if (muted && new Date(muted) > new Date()) return null;
    const members = await getJson<{ userId: string; displayName: string }[]>(`/api/v1/chats/${conversationId}/members`);
    return {
      sender: members.find((member) => member.userId === senderId)?.displayName ?? "",
      text: message.bodyText,
      mentionsMe: message.mentions.some((mention) => mention.userId === me || mention.kind === "everyone"),
    };
  } catch {
    return null;
  }
}
