import { accessToken } from "../auth/auth";
import { config } from "../config";

/** The activity badge count. Kept apart from client.ts so the app shell does not load the whole client. */
export async function activityBadgeCount(): Promise<number> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}/api/v1/activity/badge`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: { count: number } }).data.count;
}

/** The newest activity entry, for a notification inside the app. */
export async function latestActivity(): Promise<{ id: string; kind: number; actorName: string | null; place: string | null; preview: string | null; detail: string | null } | null> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}/api/v1/activity?limit=1`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: { id: string; kind: number; actorName: string | null; place: string | null; preview: string | null; detail: string | null }[] }).data[0] ?? null;
}

async function getJson<T>(path: string): Promise<T> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}${path}`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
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
