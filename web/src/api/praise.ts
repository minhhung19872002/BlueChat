import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** BlueChat's praise badges (T-537), as the server knows them: key and glyph; names come from the texts (praise.badge_*). */
export const PRAISE_BADGES = [
  { key: "thanks", glyph: "🙏" }, { key: "teamwork", glyph: "🤝" }, { key: "idea", glyph: "💡" }, { key: "helper", glyph: "🛟" },
  { key: "guide", glyph: "🧭" }, { key: "growth", glyph: "🌱" }, { key: "finisher", glyph: "🏁" }, { key: "kindness", glyph: "💛" },
] as const;

export const PRAISE_MAX_NOTE = 500;
export const PRAISE_MAX_PEOPLE = 20;

export interface PraiseInfo {
  id: string;
  badge: string;
  senderId: string;
  senderName: string | null;
  recipients: { userId: string; displayName: string }[];
  note: string | null;
  at: string;
  conversationId: string;
  messageId: string;
  teamId: string | null;
  channelId: string | null;
}

export interface NewPraise {
  badge: string;
  recipientIds: string[];
  note?: string;
}

async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  Object.assign(headers, sessionHeaders());
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return ((await response.json()) as { data: T }).data;
}

export const praiseApi = {
  /** Praise in a chat; the client id makes a retry send it only once. */
  inChat: (conversationId: string, praise: NewPraise, clientMessageId: string = crypto.randomUUID()) =>
    call<PraiseInfo>("POST", `/api/v1/chats/${conversationId}/praise`, { ...praise, clientMessageId }),
  inChannel: (teamId: string, channelId: string, praise: NewPraise, clientMessageId: string = crypto.randomUUID()) =>
    call<PraiseInfo>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/praise`, { ...praise, clientMessageId }),
  /** Praise I sent and got over the last six months, newest first. */
  history: () => call<PraiseInfo[]>("GET", "/api/v1/me/praise"),
};
