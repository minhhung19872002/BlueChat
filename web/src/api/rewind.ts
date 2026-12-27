import { config } from "../config";
import { callHeaders } from "./calls";
import { ApiError } from "./client";
import { guestHeaders } from "./guest";

/** One part of a live town hall kept for rewinding (T-1020), on the event's own time. */
export interface RewindPart { number: number; startMs: number; durationMs: number }

export interface Rewind { available: boolean; startedAt: string | null; parts: RewindPart[] }

export interface RewindManifest {
  streams: { id: string; kind: "audio" | "camera" | "screen"; participant: string; file: string; offsetMs: number; durationMs: number }[];
  events?: { atMs: number; type: string; participants?: string[] }[];
}

/** Read as whoever I am in the event: signed in, of another organisation, or a guest with a pass. A media element could not send those headers. */
async function get(callId: string, guestCode: string | null, path: string): Promise<Response> {
  const url = `/api/v1/${guestCode === null ? "" : "guest/"}calls/${callId}/rewind${path}`;
  const res = await fetch(config().apiUrl + url, guestCode === null ? { headers: callHeaders(url) } : { headers: guestHeaders(guestCode), credentials: "omit" });
  if (!res.ok) throw new ApiError(res.status, `http_${res.status}`, res.statusText);
  return res;
}

export const rewindApi = {
  index: async (callId: string, guestCode: string | null) => ((await (await get(callId, guestCode, "")).json()) as { data: Rewind }).data,
  /** A part with its files as object URLs, for the caller to revoke. */
  part: async (callId: string, guestCode: string | null, number: number) => {
    const manifest = (await (await get(callId, guestCode, `/${number}/manifest.json`)).json()) as RewindManifest;
    const files = await Promise.all(manifest.streams.map(async (s) => [s.file, URL.createObjectURL(await (await get(callId, guestCode, `/${number}/${encodeURIComponent(s.file)}`)).blob())] as const));
    return { manifest, urls: new Map(files) };
  },
};
