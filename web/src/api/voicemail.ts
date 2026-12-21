import { config } from "../config";
import { ApiError } from "./errors";
import { sessionHeaders } from "../auth/auth";

/** Whether I may leave a voicemail after a call I placed (T-760), to whom, and its longest length. */
export interface VoicemailTarget { recipientId: string; recipientName: string; maxSeconds: number;
  /** They recorded a greeting (T-761), played before I record. */
  greeting?: boolean;
  /** A typed greeting to read aloud (T-772). */
  greetingText?: string | null;
  /** The language of their default greeting (T-848), also the voice their typed one is read in. */
  greetingLanguage?: string | null;
  /** Their call answer rule (T-849) and who a transfer goes to. */
  answerRule?: "record" | "recordOrTransfer" | "greetingThenEnd" | "transfer"; transferToId?: string | null; transferToName?: string | null }

/** A voicemail left for me: "the caller, duration, date, and time of each voicemail message". */
export interface Voicemail { id: string; callerId: string; callerName: string; conversationId: string; durationSeconds: number; receivedAt: string; read: boolean }

async function call(method: string, path: string, body?: Blob | object): Promise<Response> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en", ...sessionHeaders() };
  let payload: BodyInit | undefined;
  if (body instanceof Blob) { headers["Content-Type"] = "application/octet-stream"; payload = body; }
  else if (body !== undefined) { headers["Content-Type"] = "application/json"; payload = JSON.stringify(body); }
  const response = await fetch(config().apiUrl + path, { method, headers, body: payload });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return response;
}

const data = async <T>(response: Response) => ((await response.json()) as { data: T }).data;

export const voicemailApi = {
  /** null when I may not leave one (answered, not mine, or the person takes no voicemail). */
  target: async (callId: string): Promise<VoicemailTarget | null> => {
    try {
      return await data<VoicemailTarget>(await call("GET", `/api/v1/calls/${callId}/voicemail`));
    } catch (failure) {
      if (failure instanceof ApiError && (failure.status === 403 || failure.status === 404)) return null;
      throw failure;
    }
  },
  leave: async (callId: string, audio: Blob, seconds: number) => {
    await call("POST", `/api/v1/calls/${callId}/voicemail?seconds=${Math.max(1, Math.round(seconds))}`, audio);
  },
  mine: async (): Promise<Voicemail[]> => data<Voicemail[]>(await call("GET", "/api/v1/me/voicemails")),
  /** The recording as an object URL to play. */
  audioUrl: async (id: string): Promise<string> => URL.createObjectURL(await (await call("GET", `/api/v1/me/voicemails/${id}/audio`)).blob()),
  mark: async (id: string, read: boolean) => { await call("PUT", `/api/v1/me/voicemails/${id}/read`, { read }); },
  remove: async (id: string) => { await call("DELETE", `/api/v1/me/voicemails/${id}`); },
  /** The greeting of the person I called (T-761), as an object URL. */
  calleeGreetingUrl: async (callId: string): Promise<string> =>
    URL.createObjectURL(await (await call("GET", `/api/v1/calls/${callId}/voicemail/greeting`)).blob()),
  /** My greeting (T-761): saved, deleted, or fetched (null when I have none). */
  saveGreeting: async (audio: Blob) => { await call("PUT", "/api/v1/me/voicemail-greeting", audio); },
  removeGreeting: async () => { await call("DELETE", "/api/v1/me/voicemail-greeting"); },
  greetingUrl: async (): Promise<string | null> => {
    try {
      return URL.createObjectURL(await (await call("GET", "/api/v1/me/voicemail-greeting")).blob());
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 404) return null;
      throw failure;
    }
  },
};
