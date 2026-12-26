// What the phone shared into BlueChat (T-996), left by the service worker (public/sw.js) in this browser's cache.

const CACHE = "bc-shared";
/** Long enough to sign in, short enough not to be found by the next person at the phone. */
export const SHARED_MINUTES = 30;

export interface Shared {
  id: string;
  text: string;
  files: File[];
  /** Files over the ten a message takes, which were left out. */
  left: number;
}
interface Stored { id: string; at: number; title: string; text: string; url: string; left: number; files: { name: string; type: string }[] }

const usable = () => typeof caches !== "undefined";
const pathOf = (request: Request) => new URL(request.url).pathname;

/** Title, text and address in one; apps often put the address in the text too, or the title there again. */
export function joined({ title, text, url }: Pick<Stored, "title" | "text" | "url">): string {
  const parts: string[] = [];
  for (const part of [text, title, url].map((one) => one.trim())) if (part && !parts.some((have) => have.includes(part))) parts.push(part);
  const order = [title.trim(), text.trim(), url.trim()];
  return parts.sort((a, b) => order.indexOf(a) - order.indexOf(b)).join("\n");
}

export async function readShared(id: string | null): Promise<Shared | null> {
  if (!id || !/^[0-9a-f-]{36}$/i.test(id) || !usable() || !(await caches.has(CACHE))) return null;
  await dropOldShared();
  const cache = await caches.open(CACHE);
  const stored = await (await cache.match(`/share/${id}`))?.json() as Stored | undefined;
  if (!stored) return null;
  const files = await Promise.all(stored.files.map(async (file, index) => {
    const body = await (await cache.match(`/share/${id}/${index}`))?.blob();
    return body ? [new File([body], file.name, { type: file.type })] : [];
  }));
  return { id, text: joined(stored), files: files.flat(), left: stored.left };
}

export async function dropShared(id: string): Promise<void> {
  if (!usable() || !(await caches.has(CACHE))) return;
  const cache = await caches.open(CACHE);
  for (const key of await cache.keys()) if (pathOf(key) === `/share/${id}` || pathOf(key).startsWith(`/share/${id}/`)) await cache.delete(key);
}

export async function dropAllShared(): Promise<void> {
  if (usable()) await caches.delete(CACHE);
}

/** Shares nobody came back for. */
export async function dropOldShared(now = Date.now()): Promise<void> {
  if (!usable() || !(await caches.has(CACHE))) return;
  const cache = await caches.open(CACHE);
  for (const key of await cache.keys()) {
    if (!/^\/share\/[^/]+$/.test(pathOf(key))) continue;
    const stored = await (await cache.match(key))?.json() as Stored | undefined;
    if (!stored || now - stored.at > SHARED_MINUTES * 60_000) await dropShared(pathOf(key).split("/")[2]!);
  }
}
