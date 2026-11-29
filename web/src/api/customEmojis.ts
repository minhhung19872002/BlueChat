import { useEffect, useState } from "react";
import { accessToken } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** One of the organisation's emojis (T-062); reactions name it by `key` ("custom:<id>"). */
export interface CustomEmoji {
  id: string;
  name: string;
  key: string;
  createdBy: string | null;
  canDelete: boolean;
}

export interface CustomEmojiLibrary {
  enabled: boolean;
  canUpload: boolean;
  emojis: CustomEmoji[];
}

const PREFIX = "custom:";

export const isCustomEmoji = (value: string) => value.startsWith(PREFIX);

let library: Promise<CustomEmojiLibrary> | null = null;
const images = new Map<string, Promise<string>>();
const listeners = new Set<() => void>();

async function call(method: string, path: string, body?: BodyInit): Promise<Response> {
  const token = await accessToken();
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (body !== undefined) headers["Content-Type"] = "application/octet-stream";
  const response = await fetch(config().apiUrl + path, { method, headers, body });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return response;
}

/** The library, loaded once per page and again after a change. */
export function loadCustomEmojis(): Promise<CustomEmojiLibrary> {
  library ??= call("GET", "/api/v1/emojis").then(async (response) => ((await response.json()) as { data: CustomEmojiLibrary }).data)
    .catch((error: unknown) => { library = null; throw error; });
  return library;
}

function changed() {
  library = null;
  listeners.forEach((listener) => listener());
}

export async function addCustomEmoji(name: string, file: File): Promise<void> {
  await call("POST", `/api/v1/emojis?name=${encodeURIComponent(name)}`, file);
  changed();
}

export async function deleteCustomEmoji(id: string): Promise<void> {
  await call("DELETE", `/api/v1/emojis/${id}`);
  changed();
}

/** The image of a custom emoji as an object URL (kept for the page's life: emojis are small and reused). */
export function customEmojiImage(key: string): Promise<string> {
  const id = key.slice(PREFIX.length);
  let url = images.get(id);
  if (!url) {
    url = call("GET", `/api/v1/emojis/${id}/image`).then(async (response) => URL.createObjectURL(await response.blob()));
    url.catch(() => images.delete(id));
    images.set(id, url);
  }
  return url;
}

/** The library for a component, refreshed after an upload or a deletion anywhere on the page. */
export function useCustomEmojis(enabled = true): CustomEmojiLibrary | null {
  const [value, setValue] = useState<CustomEmojiLibrary | null>(null);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const load = () => { void loadCustomEmojis().then((loaded) => { if (live) setValue(loaded); }).catch(() => { if (live) setValue(null); }); };
    load();
    listeners.add(load);
    return () => { live = false; listeners.delete(load); };
  }, [enabled]);
  return value;
}
