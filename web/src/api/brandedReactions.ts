import { useEffect, useState } from "react";
import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";

/** One of the organisation's branded meeting reactions (T-341); a call carries it by `key` (its id, 32 hex digits). */
export interface BrandedReaction { id: string; name: string; key: string }

/** A branded reaction ready to show: its image as an object URL. */
export interface ShownReaction { key: string; name: string; image: string }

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

export const brandedReactionsApi = {
  list: async () => ((await (await call("GET", "/api/v1/meeting-reactions")).json()) as { data: BrandedReaction[] }).data,
  add: async (name: string, file: File) => ((await (await call("POST", `/api/v1/admin/meeting-reactions?name=${encodeURIComponent(name)}`, file)).json()) as
    { data: BrandedReaction }).data,
  remove: async (id: string) => { await call("DELETE", `/api/v1/admin/meeting-reactions/${id}`); },
  /** The image as an object URL (the request carries the session, which a plain img src would not on every set-up). */
  image: async (id: string) => URL.createObjectURL(await (await call("GET", `/api/v1/meeting-reactions/${id}/image`)).blob()),
};

/** The organisation's branded reactions with their images, for the meeting controls; none when they cannot be loaded. */
export function useBrandedReactions(enabled: boolean): ShownReaction[] {
  const [shown, setShown] = useState<ShownReaction[]>([]);
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    const urls: string[] = [];
    void brandedReactionsApi.list().then(async (list) => {
      const loaded = await Promise.all(list.map(async (item) => {
        const image = await brandedReactionsApi.image(item.id).catch(() => null);
        if (image) urls.push(image);
        return image ? { key: item.key, name: item.name, image } : null;
      }));
      if (live) setShown(loaded.filter((item): item is ShownReaction => item !== null));
    }).catch(() => undefined);
    return () => { live = false; urls.forEach((url) => URL.revokeObjectURL(url)); };
  }, [enabled]);
  return shown;
}
