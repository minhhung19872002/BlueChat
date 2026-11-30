import { api } from "../api/client";

/** Browser support for Web Push (service workers, the Push API and notifications). */
export const pushSupported = () => typeof window !== "undefined" && "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;

function keyBytes(base64url: string): Uint8Array {
  const base64 = base64url.replace(/-/g, "+").replace(/_/g, "/") + "=".repeat((4 - (base64url.length % 4)) % 4);
  return Uint8Array.from(atob(base64), (char) => char.charCodeAt(0));
}

async function registration() {
  return navigator.serviceWorker.register("/sw.js");
}

/** Whether this browser is subscribed now. */
export async function pushEnabled(): Promise<boolean> {
  if (!pushSupported() || Notification.permission !== "granted") return false;
  const existing = await navigator.serviceWorker.getRegistration("/sw.js");
  return Boolean(await existing?.pushManager.getSubscription());
}

/** Asks for permission, subscribes with the server's VAPID key and registers the subscription; false when refused. */
export async function enablePush(): Promise<boolean> {
  if (!pushSupported()) return false;
  const config = await api.pushConfig();
  if (!config.enabled || !config.publicKey) return false;
  if (await Notification.requestPermission() !== "granted") return false;
  const worker = await registration();
  const subscription = await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(config.publicKey) as BufferSource });
  const json = subscription.toJSON();
  await api.pushSubscribe(subscription.endpoint, json.keys?.p256dh ?? "", json.keys?.auth ?? "");
  return true;
}

export async function disablePush(): Promise<void> {
  if (!pushSupported()) return;
  const subscription = await (await navigator.serviceWorker.getRegistration("/sw.js"))?.pushManager.getSubscription();
  if (!subscription) return;
  await api.pushUnsubscribe(subscription.endpoint);
  await subscription.unsubscribe();
}
