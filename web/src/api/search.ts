import { sessionHeaders } from "../auth/auth";
import { config } from "../config";

/** Results of the search across BlueChat (spec 8.6). */
export interface SearchResults {
  messages: { messageId: string; conversationId: string; sequence: number; teamId: string | null; channelId: string | null; postId: string | null;
    senderId: string; senderName: string | null; text: string; sentAt: string; place: string | null }[];
  people: { userId: string; displayName: string; email: string | null }[];
  teams: { teamId: string; teamName: string; channelId: string | null; channelName: string | null }[];
  files: { fileId: string; name: string; size: number; messageId: string; conversationId: string; sequence: number; teamId: string | null; channelId: string | null;
    sentAt: string; place: string | null;
    /** For the grid's picture (T-847): images the server marked safe to show inline. */
    contentType?: string | null; inline?: boolean }[];
  /** More messages or files after these (the one kind asked for): pass it back as `cursor`. */
  next?: string | null;
}

export interface SearchFilters {
  scope?: "all" | "messages" | "people" | "teams" | "files"; hasFile?: boolean; mentionsMe?: boolean;
  /** Messages by this person; messages sent after this instant (T-111). */
  from?: string; after?: string;
  /** Messages sent before this instant. */
  before?: string;
  /** Messages with a file of this kind (image, video, audio, pdf, document, spreadsheet, presentation; T-364). */
  fileType?: string;
  /** Hits of each kind, 1–50 (the box shows a few; the results page more). */
  limit?: number;
  /** Messages and files of one team, or one of its channels (T-111). */
  teamId?: string; channelId?: string;
  /** The `next` of the page before (messages or files only). */
  cursor?: string;
  /** Channel posts whose subject has these words; messages of one chat (T-709: "Subject:", "In:" a group chat). */
  subject?: string; chatId?: string;
  /** Leave out messages sent through an app or by a bot (T-710). */
  hideApps?: boolean;
}

// The shell's search box loads with every page, so it calls the API without the full client.
async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  Object.assign(headers, sessionHeaders());
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!response.ok) throw new Error(`http_${response.status}`);
  return ((await response.json()) as { data: T }).data;
}

export const searchApi = {
  search: (query: string, filters: SearchFilters = {}) => {
    const params = new URLSearchParams({ q: query, scope: filters.scope ?? "all" });
    if (filters.hasFile) params.set("hasFile", "true");
    if (filters.mentionsMe) params.set("mentionsMe", "true");
    if (filters.from) params.set("from", filters.from);
    if (filters.after) params.set("after", filters.after);
    if (filters.before) params.set("before", filters.before);
    if (filters.fileType) params.set("fileType", filters.fileType);
    if (filters.limit) params.set("limit", String(filters.limit));
    if (filters.teamId) params.set("teamId", filters.teamId);
    if (filters.channelId) params.set("channelId", filters.channelId);
    if (filters.cursor) params.set("cursor", filters.cursor);
    if (filters.subject) params.set("subject", filters.subject);
    if (filters.chatId) params.set("chatId", filters.chatId);
    if (filters.hideApps) params.set("hideApps", "true");
    return call<SearchResults>("GET", `/api/v1/search?${params.toString()}`);
  },
  /** A person found by search opens the one-on-one chat with them. */
  chatWith: (userId: string) => call<{ id: string }>("POST", "/api/v1/chats/direct", { userId }),
  /** "/chat" sends a quick message from the search box (T-114). */
  quickMessage: (conversationId: string, text: string) =>
    call<{ id: string; sequence: number }>("POST", `/api/v1/chats/${conversationId}/messages`, { clientMessageId: crypto.randomUUID(), text }),
};
