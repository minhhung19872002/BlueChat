import { accessToken } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** A poll on its message (T-041). */
export interface PollInfo {
  id: string;
  question: string;
  options: { id: number; text: string }[];
  multipleSelections: boolean;
  recordNames: boolean;
  shareResults: boolean;
  closed: boolean;
  createdBy: string;
}

/** Results as the user may see them: counts (creator, or respondents when shared), voters (creator, names recorded). */
export interface PollResults {
  pollId: string;
  closed: boolean;
  isCreator: boolean;
  myChoices: number[];
  responses: number;
  counts: Record<string, number> | null;
  voters: { userId: string; displayName: string | null; choices: number[] }[] | null;
}

export interface NewPoll { question: string; options: string[]; multipleSelections: boolean; recordNames: boolean; shareResults: boolean }

// Polls show inside messages everywhere, so they call the API without the full client.
async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
  const token = await accessToken();
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const response = await fetch(config().apiUrl + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return ((await response.json()) as { data: T }).data;
}

export const pollsApi = {
  createInChat: (conversationId: string, poll: NewPoll) =>
    call<unknown>("POST", `/api/v1/chats/${conversationId}/polls`, { clientMessageId: crypto.randomUUID(), ...poll }),
  createInChannel: (teamId: string, channelId: string, poll: NewPoll) =>
    call<unknown>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/polls`, { clientMessageId: crypto.randomUUID(), ...poll }),
  results: (pollId: string) => call<PollResults>("GET", `/api/v1/polls/${pollId}`),
  vote: (pollId: string, choices: number[]) => call<PollResults>("PUT", `/api/v1/polls/${pollId}/vote`, { choices }),
  close: (pollId: string) => call<PollResults>("POST", `/api/v1/polls/${pollId}/close`),
};
