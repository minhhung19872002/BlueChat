/* BlueChat service worker: shows Web Push notifications (spec 8.4) and opens the place they are about. The server sends
   { title, body, url, tag } encrypted for this browser (RFC 8291); the browser decrypts it before this runs. An incoming
   call adds { call: { id, answer, decline } }: the notification answers (opens /calls?answer=<id>) or declines in place.
   It also counts what is unread on the installed app's icon, and takes what the phone shares into BlueChat (T-996, docs/00 D153). */
// Take over open pages at once, so a click can navigate them (WindowClient.navigate needs a controlled page).
self.addEventListener("install", () => { self.skipWaiting(); });
self.addEventListener("activate", (event) => { event.waitUntil(self.clients.claim()); });

/** Only BlueChat's own paths ("/chat…"), never another site ("//elsewhere"). */
const ownPath = (url) => typeof url === "string" && url.startsWith("/") && !url.startsWith("//") && !url.startsWith("/\\");

/** A call push ({ call: { id, answer, decline } }, T-132): a GUID for the call, labels for the two buttons. */
const callOf = (data) => {
  const call = data && typeof data.call === "object" ? data.call : null;
  return call && typeof call.id === "string" && /^[0-9a-f-]{36}$/i.test(call.id) ? call : null;
};

/** The installed app keeps this cache while someone is signed in (layout/appIcon.ts): without it there is no icon to count on. */
const INSTALLED = "bc-installed";

/** What is unread, on the icon of the installed app: the same count as the open app's, which does this itself. */
async function countOnIcon() {
  if (!("setAppBadge" in self.navigator) || !(await self.caches.has(INSTALLED))) return;
  const windows = await self.clients.matchAll({ type: "window" });
  if (windows.some((client) => client.visibilityState === "visible")) return;
  const read = async (path) => {
    const response = await fetch(path, { credentials: "same-origin", headers: { "X-BlueChat-Csrf": "1" } });
    if (!response.ok) throw new Error(`http_${response.status}`);
    return (await response.json()).data;
  };
  const [chats, teams] = await Promise.all([read("/api/v1/chats?includeHidden=true"), read("/api/v1/activity/teams-badge")]);
  const unread = chats.filter((chat) => (chat.unreadCount > 0 || chat.markedUnread) && !(chat.mutedUntil && new Date(chat.mutedUntil) > new Date())).length;
  await self.navigator.setAppBadge(unread + teams.count);
}

self.addEventListener("push", (event) => {
  event.waitUntil(countOnIcon().catch(() => undefined));
  let data = {};
  try { data = event.data ? event.data.json() : {}; } catch { data = {}; }
  const title = typeof data.title === "string" && data.title ? data.title : "BlueChat";
  const call = callOf(data);
  if (call) {
    // An incoming call stays until answered, declined or the ringing ends (the push lives only that long).
    event.waitUntil(self.registration.showNotification(title, {
      body: typeof data.body === "string" ? data.body : "",
      tag: `call-${call.id}`,
      requireInteraction: true,
      icon: "/icons/bluechat-192.png",
      badge: "/icons/bluechat-192.png",
      actions: [
        { action: "answer", title: typeof call.answer === "string" ? call.answer : "Answer" },
        { action: "decline", title: typeof call.decline === "string" ? call.decline : "Decline" },
      ],
      data: { url: `/calls?answer=${call.id}`, callId: call.id },
    }));
    return;
  }

  event.waitUntil(self.registration.showNotification(title, {
    body: typeof data.body === "string" ? data.body : "",
    tag: typeof data.tag === "string" ? data.tag : undefined,
    // An urgent message's reminders replace its notification and alert again (T-032).
    renotify: data.renotify === true && typeof data.tag === "string",
    icon: "/icons/bluechat-192.png",
    badge: "/icons/bluechat-192.png",
    data: { url: ownPath(data.url) ? data.url : "/activity" },
  }));
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  const callId = event.notification.data?.callId;
  if (callId && event.action === "decline") {
    // Declined from the notification: the session cookie goes with the request (same origin), plus the CSRF header.
    event.waitUntil(fetch(`/api/v1/calls/${callId}/decline`, {
      method: "POST", credentials: "same-origin", headers: { "X-BlueChat-Csrf": "1" },
    }).catch(() => undefined));
    return;
  }

  const url = new URL(event.notification.data?.url ?? "/activity", self.location.origin).href;
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
    const open = windows.find((client) => new URL(client.url).origin === self.location.origin);
    if (open) {
      await open.focus();
      try {
        if ("navigate" in open) { await open.navigate(url); return; }
      } catch {
        // The page is not controlled yet: open the place in a new window instead.
      }
    }
    await self.clients.openWindow(url);
  })());
});

/** What the phone shared, until the person chose a chat (modules/share/shared.ts reads and deletes it). */
const SHARED = "bc-shared";
const SHARED_FILES = 10;
const SHARED_BYTES = 200 * 1024 * 1024;
const SHARED_KEPT = 5;

/** One share with its files. */
async function dropShared(cache, path) {
  for (const key of await cache.keys()) {
    const at = new URL(key.url).pathname;
    if (at === path || at.startsWith(`${path}/`)) await cache.delete(key);
  }
}

/**
 * The phone's share sheet posts to /share (manifest share_target). Nothing goes to the server: the content waits in this browser and the
 * page asks which chat it is for, also after signing in. Any site can make a browser post a form here, and the browser does not say who did;
 * so this only ever fills a page that asks, never sends, and what names another site as its origin is refused.
 */
async function takeShared(request) {
  // A relative address is not taken by every engine in a worker.
  const go = (query) => Response.redirect(new URL(`/share?${query}`, self.location.origin).href, 303);
  const id = self.crypto.randomUUID();
  try {
    if (/^https?:/.test(request.referrer) && new URL(request.referrer).origin !== self.location.origin) return go("problem=failed");
    const form = await request.formData();
    const text = (name) => { const value = form.get(name); return typeof value === "string" ? value.slice(0, 20000) : ""; };
    const all = form.getAll("files").filter((file) => typeof file !== "string" && (file.size > 0 || file.name));
    const files = all.slice(0, SHARED_FILES);
    if (files.reduce((sum, file) => sum + file.size, 0) > SHARED_BYTES) return go("problem=size");
    const cache = await self.caches.open(SHARED);
    for (let i = 0; i < files.length; i++) await cache.put(`/share/${id}/${i}`, new Response(files[i]));
    // Last: a share is there once this is.
    await cache.put(`/share/${id}`, new Response(JSON.stringify({
      id, at: Date.now(), title: text("title"), text: text("text"), url: text("url"), left: all.length - files.length,
      files: files.map((file) => ({ name: file.name, type: file.type })),
    })));
    const shares = (await cache.keys()).filter((key) => /^\/share\/[^/]+$/.test(new URL(key.url).pathname));
    for (const old of shares.slice(0, -SHARED_KEPT)) await dropShared(cache, new URL(old.url).pathname);
    return go(`id=${id}`);
  } catch {
    // No room left, or not a form: said on the page.
    await self.caches.open(SHARED).then((cache) => dropShared(cache, `/share/${id}`)).catch(() => undefined);
    return go("problem=failed");
  }
}

self.addEventListener("fetch", (event) => {
  const request = event.request;
  if (request.method !== "POST" || request.mode !== "navigate" || request.destination !== "document") return;
  const url = new URL(request.url);
  if (url.origin === self.location.origin && url.pathname === "/share") event.respondWith(takeShared(request));
});
