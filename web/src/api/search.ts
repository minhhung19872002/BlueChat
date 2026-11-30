import { accessToken } from "../auth/auth";
import { config } from "../config";

/** Results of the search across BlueChat (spec 8.6). */
export interface SearchResults {
  messages: { messageId: string; conversationId: string; sequence: number; teamId: string | null; channelId: string | null; postId: string | null;
    senderId: string; senderName: string | null; text: string; sentAt: string; place: string | null }[];
  people: { userId: string; displayName: string; email: string | null }[];
  teams: { teamId: string; teamName: string; channelId: string | null; channelName: string | null }[];
  files: { fileId: string; name: string; size: number; messageId: string; conversationId: string; sequence: number; teamId: string | null; channelId: string | null;
    sentAt: string; place: string | null }[];
}

export interface SearchFilters { scope?: "all" | "messages" | "people" | "teams" | "files"; hasFile?: boolean; mentionsMe?: boolean }

// The shell's search box loads with every page, so it calls the API without the full client.
async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const token = await accessToken();
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  if (token) headers.Authorization = `Bearer ${token}`;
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
    return call<SearchResults>("GET", `/api/v1/search?${params.toString()}`);
  },
  /** A person found by search opens the one-on-one chat with them. */
  chatWith: (userId: string) => call<{ id: string }>("POST", "/api/v1/chats/direct", { userId }),
};
