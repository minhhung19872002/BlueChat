/* BlueChat service worker: shows Web Push notifications (spec 8.4) and opens the place they are about. The server sends
   { title, body, url, tag } encrypted for this browser (RFC 8291); the browser decrypts it before this runs. An incoming
   call adds { call: { id, answer, decline } }: the notification answers (opens /calls?answer=<id>) or declines in place. */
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

self.addEventListener("push", (event) => {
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
