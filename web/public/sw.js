/* BlueChat service worker: shows Web Push notifications (spec 8.4) and opens the place they are about. The server sends
   { title, body, url, tag } encrypted for this browser (RFC 8291); the browser decrypts it before this runs. */
// Take over open pages at once, so a click can navigate them (WindowClient.navigate needs a controlled page).
self.addEventListener("install", () => { self.skipWaiting(); });
self.addEventListener("activate", (event) => { event.waitUntil(self.clients.claim()); });

/** Only BlueChat's own paths ("/chat…"), never another site ("//elsewhere"). */
const ownPath = (url) => typeof url === "string" && url.startsWith("/") && !url.startsWith("//") && !url.startsWith("/\\");

self.addEventListener("push", (event) => {
  let data = {};
  try { data = event.data ? event.data.json() : {}; } catch { data = {}; }
  const title = typeof data.title === "string" && data.title ? data.title : "BlueChat";
  event.waitUntil(self.registration.showNotification(title, {
    body: typeof data.body === "string" ? data.body : "",
    tag: typeof data.tag === "string" ? data.tag : undefined,
    icon: "/icons/bluechat-192.png",
    badge: "/icons/bluechat-192.png",
    data: { url: ownPath(data.url) ? data.url : "/activity" },
  }));
});

self.addEventListener("notificationclick", (event) => {
  event.notification.close();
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
