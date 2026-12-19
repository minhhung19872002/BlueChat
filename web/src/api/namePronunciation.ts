import { config } from "../config";
import { ApiError } from "./errors";
import { sessionHeaders } from "../auth/auth";

/** Name pronunciation (T-751): my recording is saved or deleted; anyone's is fetched as an object URL to play. */
async function call(method: string, path: string, body?: Blob): Promise<Response> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en", ...sessionHeaders() };
  if (body !== undefined) headers["Content-Type"] = "application/octet-stream";
  const response = await fetch(config().apiUrl + path, { method, headers, body });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return response;
}

export const namePronunciationApi = {
  save: async (audio: Blob) => { await call("PUT", "/api/v1/me/name-pronunciation", audio); },
  remove: async () => { await call("DELETE", "/api/v1/me/name-pronunciation"); },
  /** null when they have none. */
  url: async (userId: string): Promise<string | null> => {
    try {
      return URL.createObjectURL(await (await call("GET", `/api/v1/people/${userId}/name-pronunciation`)).blob());
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 404) return null;
      throw failure;
    }
  },
};
