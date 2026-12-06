import { sessionHeaders } from "../auth/auth";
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
  /** The deadline, when the creator set one: no votes from then on. */
  closesAt?: string | null;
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
  closesAt?: string | null;
}

/** A poll prepared before a meeting (T-171); launched once into its chat. */
export interface PollDraft { id: string; question: string; options: string[]; multipleSelections: boolean; recordNames: boolean; shareResults: boolean; launchedMessageId: string | null }

export interface NewPoll { question: string; options: string[]; multipleSelections: boolean; recordNames: boolean; shareResults: boolean; closesAt?: string | null }

// Polls show inside messages everywhere, so they call the API without the full client.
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

export const pollsApi = {
  createInChat: (conversationId: string, poll: NewPoll) =>
    call<unknown>("POST", `/api/v1/chats/${conversationId}/polls`, { clientMessageId: crypto.randomUUID(), ...poll }),
  createInChannel: (teamId: string, channelId: string, poll: NewPoll) =>
    call<unknown>("POST", `/api/v1/teams/${teamId}/channels/${channelId}/polls`, { clientMessageId: crypto.randomUUID(), ...poll }),
  results: (pollId: string) => call<PollResults>("GET", `/api/v1/polls/${pollId}`),
  /** Polls prepared for a meeting (T-171), for those who run it. */
  drafts: (meetingId: string) => call<PollDraft[]>("GET", `/api/v1/meetings/${meetingId}/poll-drafts`),
  addDraft: (meetingId: string, poll: NewPoll) => call<PollDraft>("POST", `/api/v1/meetings/${meetingId}/poll-drafts`, poll),
  removeDraft: (meetingId: string, draftId: string) => call<boolean>("DELETE", `/api/v1/meetings/${meetingId}/poll-drafts/${draftId}`),
  launchDraft: (meetingId: string, draftId: string) => call<PollDraft>("POST", `/api/v1/meetings/${meetingId}/poll-drafts/${draftId}/launch`),
  vote: (pollId: string, choices: number[]) => call<PollResults>("PUT", `/api/v1/polls/${pollId}/vote`, { choices }),
  close: (pollId: string) => call<PollResults>("POST", `/api/v1/polls/${pollId}/close`),
  /** The results as CSV, for the creator (T-041). */
  exportCsv: async (pollId: string): Promise<Blob> => {
    const headers: Record<string, string> = { Accept: "text/csv" };
    Object.assign(headers, sessionHeaders());
    const response = await fetch(`${config().apiUrl}/api/v1/polls/${pollId}/export`, { headers });
    if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
    return response.blob();
  },
};
