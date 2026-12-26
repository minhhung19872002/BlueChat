// @vitest-environment node
import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { dropAllShared, dropOldShared, joined, readShared, SHARED_MINUTES } from "./shared";

const ORIGIN = "https://chat.example.test";
/** The Cache API as far as these use it. */
class FakeCaches {
  readonly all = new Map<string, Map<string, Response>>();
  has = async (name: string) => this.all.has(name);
  delete = async (name: string) => this.all.delete(name);
  open = async (name: string) => {
    if (!this.all.has(name)) this.all.set(name, new Map());
    const map = this.all.get(name)!;
    const at = (key: string | { url: string }) => new URL(typeof key === "string" ? key : key.url, ORIGIN).href;
    return {
      put: async (key: string, value: Response) => { map.set(at(key), value); },
      match: async (key: string | { url: string }) => map.get(at(key))?.clone(),
      delete: async (key: string | { url: string }) => map.delete(at(key)),
      keys: async () => [...map.keys()].map((url) => ({ url })),
    };
  };
}

let caches: FakeCaches;
let handlers: Record<string, (event: unknown) => void>;
let setAppBadge: ReturnType<typeof vi.fn>;
let fetched: ReturnType<typeof vi.fn>;
let windows: { visibilityState: string }[];
beforeEach(() => {
  caches = new FakeCaches();
  vi.stubGlobal("caches", caches);
  handlers = {};
  windows = [];
  setAppBadge = vi.fn(async () => undefined);
  fetched = vi.fn(async (path: string) => Response.json({ data: path.includes("teams-badge") ? { count: 2 }
    : [{ unreadCount: 3, markedUnread: false, mutedUntil: null }, { unreadCount: 1, markedUnread: false, mutedUntil: "2999-01-01T00:00:00Z" }, { unreadCount: 0, markedUnread: true, mutedUntil: null }] }));
  const self = {
    addEventListener: (name: string, handler: (event: unknown) => void) => { handlers[name] = handler; }, location: { origin: ORIGIN }, crypto, caches,
    navigator: { setAppBadge }, clients: { matchAll: async () => windows }, registration: { showNotification: vi.fn(async () => undefined) },
  };
  runInNewContext(readFileSync("public/sw.js", "utf8"), { self, fetch: fetched, Response, URL, Promise, Date, JSON, Error });
});

const share = async (form: FormData, more: Record<string, unknown> = {}): Promise<Response | null> => {
  let answer: Promise<Response> | null = null;
  handlers.fetch!({ request: { method: "POST", mode: "navigate", destination: "document", url: `${ORIGIN}/share`, referrer: "", formData: async () => form, ...more }, respondWith: (given: Promise<Response>) => { answer = given; } });
  return answer;
};
const idOf = (response: Response | null) => new URL(response!.headers.get("location")!).searchParams.get("id");
const form = (text: string, ...files: File[]) => { const data = new FormData(); data.set("text", text); for (const file of files) data.append("files", file); return data; };

describe("what the phone shares (T-996)", () => {
  it("waits in this browser, asks nothing of the server, and is whole for the page", async () => {
    const response = await share(form("Look", new File(["abc"], "Ảnh 1.png", { type: "image/png" })));
    expect(response!.status).toBe(303);
    expect(fetched).not.toHaveBeenCalled();
    const got = await readShared(idOf(response));
    expect(got).toMatchObject({ text: "Look", left: 0 });
    expect([got!.files[0]!.name, got!.files[0]!.type, await got!.files[0]!.text()]).toEqual(["Ảnh 1.png", "image/png", "abc"]);
  });

  it("answers only a page's own POST to /share, and refuses one that comes from another site", async () => {
    for (const more of [{ method: "GET" }, { mode: "cors" }, { destination: "iframe" }, { url: `${ORIGIN}/api/v1/chats` }, { url: "https://other.example.test/share" }]) expect(await share(form("x"), more)).toBeNull();
    const refused = await share(form("x"), { referrer: "https://evil.example.test/page" });
    expect(refused!.headers.get("location")).toBe(`${ORIGIN}/share?problem=failed`);
    expect(caches.all.size).toBe(0);
  });

  it("takes ten files, says how many were left, and keeps the five latest shares", async () => {
    const ids: (string | null)[] = [];
    for (let i = 0; i < 6; i++) ids.push(idOf(await share(form(`n${i}`, ...Array.from({ length: 12 }, (_, n) => new File(["x"], `${n}.txt`))))));
    expect(await readShared(ids[0]!)).toBeNull();
    const last = await readShared(ids[5]!);
    expect([last!.files.length, last!.left]).toEqual([10, 2]);
    expect(caches.all.get("bc-shared")!.size).toBe(5 * 11);
  });

  it("is gone after half an hour and on sign-out", async () => {
    const id = idOf(await share(form("Look", new File(["abc"], "a.txt"))));
    await dropOldShared(Date.now() + (SHARED_MINUTES - 1) * 60_000);
    expect(await readShared(id)).not.toBeNull();
    await dropOldShared(Date.now() + (SHARED_MINUTES + 1) * 60_000);
    expect(caches.all.get("bc-shared")!.size).toBe(0);
    await share(form("Again"));
    await dropAllShared();
    expect(caches.all.has("bc-shared")).toBe(false);
  });

  it("leaves nothing behind when there is no room", async () => {
    const open = caches.open;
    caches.open = async (name) => { const cache = await open(name); return { ...cache, put: async (key: string, value: Response) => { if (key.endsWith("/1")) throw new Error("QuotaExceededError"); await cache.put(key, value); } }; };
    const response = await share(form("x", new File(["a"], "a"), new File(["b"], "b")));
    expect(response!.headers.get("location")).toContain("problem=failed");
    expect(caches.all.get("bc-shared")!.size).toBe(0);
  });

  it("says a title, a text and an address once each", () => {
    expect(joined({ title: "News", text: "Read this https://a.test/1", url: "https://a.test/1" })).toBe("News\nRead this https://a.test/1");
    expect(joined({ title: "", text: "", url: "https://a.test/1" })).toBe("https://a.test/1");
    expect(joined({ title: "News", text: "News", url: "" })).toBe("News");
  });
});

describe("the count on the installed icon after a push (T-996)", () => {
  const push = async () => { const waits: Promise<unknown>[] = []; handlers.push!({ data: { json: () => ({ title: "Hi" }) }, waitUntil: (one: Promise<unknown>) => waits.push(one) }); await Promise.all(waits); };
  it("counts unread chats, muted ones aside, and channels; only for the installed app, and not while it is on screen", async () => {
    await push();
    expect(fetched).not.toHaveBeenCalled();
    await caches.open("bc-installed");
    windows = [{ visibilityState: "visible" }];
    await push();
    expect(fetched).not.toHaveBeenCalled();
    windows = [];
    await push();
    expect(setAppBadge).toHaveBeenCalledWith(4);
    fetched.mockResolvedValue(new Response("", { status: 401 }));
    await push(); // signed out: the count stays as it was, the notification still shows
    expect(setAppBadge).toHaveBeenCalledTimes(1);
  });
});
