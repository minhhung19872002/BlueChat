import { accessToken } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./client";

/** Bytes per PATCH; the server stores 8 MiB parts, so this keeps one request per part. */
export const CHUNK_BYTES = 8 * 1024 * 1024;
const TUS = "1.0.0";
const RETRY_DELAYS_MS = [1_000, 3_000, 5_000, 10_000];

export interface UploadProgress { sent: number; total: number }

/**
 * Uploads a file with the tus 1.0 protocol (spec §8.7: resumable). After a failed chunk the client asks the server for
 * the offset it holds (HEAD) and continues from there, so a dropped connection costs at most one chunk.
 * Returns the file id to attach to a message.
 */
export async function uploadFile(target: string | { teamId: string; channelId: string }, file: File, onProgress?: (progress: UploadProgress) => void,
  signal?: AbortSignal, wait: (ms: number) => Promise<void> = delay): Promise<string> {
  const base = config().apiUrl;
  // A chat upload names its conversation; a channel upload its team and channel.
  const owner = typeof target === "string" ? `conversationId ${b64(target)}` : `teamId ${b64(target.teamId)},channelId ${b64(target.channelId)}`;
  const created = await send(`${base}/api/v1/files`, "POST", {
    "Upload-Length": String(file.size),
    "Upload-Metadata": `${owner},filename ${b64(file.name)}`,
  }, undefined, signal);
  const location = created.headers.get("Location");
  if (!location) throw new ApiError(created.status, "upload_invalid", "");
  const id = location.split("/").pop()!;
  const url = `${base}/api/v1/files/${id}`;

  let offset = Number(created.headers.get("Upload-Offset") ?? 0);
  let failures = 0;
  while (offset < file.size) {
    try {
      const response = await send(url, "PATCH", { "Upload-Offset": String(offset), "Content-Type": "application/offset+octet-stream" },
        file.slice(offset, offset + CHUNK_BYTES), signal);
      offset = Number(response.headers.get("Upload-Offset"));
      failures = 0;
      onProgress?.({ sent: offset, total: file.size });
    } catch (error) {
      if (signal?.aborted || (error instanceof ApiError && error.status !== 409 && error.status < 500)) throw error;
      const pause = RETRY_DELAYS_MS[failures++];
      if (pause === undefined) throw error;
      await wait(pause);
      try {
        const head = await send(url, "HEAD", {}, undefined, signal);
        offset = Number(head.headers.get("Upload-Offset"));
      } catch (headError) {
        // Still offline: the next round retries (and asks again) until the retries run out.
        if (signal?.aborted || (headError instanceof ApiError && headError.status < 500)) throw headError;
      }
    }
  }

  return id;
}

async function send(url: string, method: string, extra: Record<string, string>, body: Blob | undefined, signal?: AbortSignal): Promise<Response> {
  const token = await accessToken();
  const headers: Record<string, string> = { "Tus-Resumable": TUS, "Accept-Language": document.documentElement.lang || "en", ...extra };
  if (token) headers.Authorization = `Bearer ${token}`;
  const response = await fetch(url, { method, headers, body, signal });
  if (!response.ok) {
    let code = `http_${response.status}`;
    let title = response.statusText;
    try {
      const problem = await response.json() as { code?: string; title?: string };
      code = problem.code ?? code;
      title = problem.title ?? title;
    } catch {
      // HEAD and some errors have no body.
    }
    throw new ApiError(response.status, code, title);
  }

  return response;
}

/** A file's bytes as an object URL, for images and downloads (an <img> cannot send the bearer token). */
export async function fileObjectUrl(fileId: string): Promise<string> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}/api/v1/files/${fileId}/content`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
  return URL.createObjectURL(await response.blob());
}

/** The image of a group chat as an object URL. */
export function conversationImageUrl(conversationId: string): Promise<string> {
  return imageObjectUrl(`/api/v1/chats/${conversationId}/image`);
}

/** A team's image as an object URL. */
export function teamImageUrl(teamId: string): Promise<string> {
  return imageObjectUrl(`/api/v1/teams/${teamId}/image`);
}

/** BlueChat's own copy of a link preview image (the viewer never contacts the linked site). */
export function linkPreviewImageUrl(conversationId: string, messageId: string): Promise<string> {
  return imageObjectUrl(`/api/v1/chats/${conversationId}/messages/${messageId}/link-preview/image`);
}

async function imageObjectUrl(path: string): Promise<string> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}${path}`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
  return URL.createObjectURL(await response.blob());
}

function b64(value: string): string {
  return btoa(String.fromCharCode(...new TextEncoder().encode(value)));
}

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

/** The start of a text file, decoded as UTF-8, for a preview shown as plain text (never as HTML). */
export async function fileText(fileId: string, maxBytes = 256 * 1024): Promise<string> {
  const token = await accessToken();
  const response = await fetch(`${config().apiUrl}/api/v1/files/${fileId}/content`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
  const bytes = new Uint8Array(await response.arrayBuffer());
  return new TextDecoder("utf-8", { fatal: false }).decode(bytes.subarray(0, maxBytes));
}
