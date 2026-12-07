import { useEffect, useState } from "react";
import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** One sticker of the organisation's library (docs/00 D82); a message names it by `key` ("sticker:<id>"). */
export interface Sticker {
  id: string;
  name: string;
  key: string;
  createdBy: string | null;
  canDelete: boolean;
}

export interface StickerLibrary {
  enabled: boolean;
  canUpload: boolean;
  stickers: Sticker[];
}

const PREFIX = "sticker:";

let library: Promise<StickerLibrary> | null = null;
const images = new Map<string, Promise<string>>();
const listeners = new Set<() => void>();

async function call(method: string, path: string, body?: BodyInit): Promise<Response> {
  const headers: Record<string, string> = { Accept: "application/json", "Accept-Language": document.documentElement.lang || "en" };
  Object.assign(headers, sessionHeaders());
  if (body !== undefined) headers["Content-Type"] = "application/octet-stream";
  const response = await fetch(config().apiUrl + path, { method, headers, body });
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { code?: string; title?: string } | null;
    throw new ApiError(response.status, problem?.code ?? `http_${response.status}`, problem?.title ?? response.statusText);
  }
  return response;
}

/** The library, loaded once per page and again after a change. */
export function loadStickers(): Promise<StickerLibrary> {
  library ??= call("GET", "/api/v1/stickers").then(async (response) => ((await response.json()) as { data: StickerLibrary }).data)
    .catch((error: unknown) => { library = null; throw error; });
  return library;
}

function changed() {
  library = null;
  listeners.forEach((listener) => listener());
}

export async function addSticker(name: string, file: File): Promise<void> {
  await call("POST", `/api/v1/stickers?name=${encodeURIComponent(name)}`, file);
  changed();
}

export async function deleteSticker(id: string): Promise<void> {
  await call("DELETE", `/api/v1/stickers/${id}`);
  changed();
}

/** The image of a sticker as an object URL (kept for the page's life, like custom emojis). */
export function stickerImage(key: string): Promise<string> {
  const id = key.startsWith(PREFIX) ? key.slice(PREFIX.length) : key;
  let url = images.get(id);
  if (!url) {
    url = call("GET", `/api/v1/stickers/${id}/image`).then(async (response) => URL.createObjectURL(await response.blob()));
    url.catch(() => images.delete(id));
    images.set(id, url);
  }
  return url;
}

/** The HTML of a message that is this sticker alone; its name is the text (previews, search, screen readers). */
export function stickerMessage(sticker: Pick<Sticker, "key" | "name">): { html: string; text: string } {
  const span = document.createElement("span");
  span.setAttribute("data-type", "sticker");
  span.setAttribute("data-id", sticker.key);
  span.textContent = sticker.name;
  return { html: `<p>${span.outerHTML}</p>`, text: sticker.name };
}

/** The library for a component, refreshed after an upload or a deletion anywhere on the page. */
export function useStickers(enabled = true): StickerLibrary | null {
  const [value, setValue] = useState<StickerLibrary | null>(null);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const load = () => { void loadStickers().then((loaded) => { if (live) setValue(loaded); }).catch(() => { if (live) setValue(null); }); };
    load();
    listeners.add(load);
    return () => { live = false; listeners.delete(load); };
  }, [enabled]);
  return value;
}
