/**
 * The desktop app's bridge (spec Phase 13, docs/00 D69). Inside the Windows app the page runs in WebView2, which gives it
 * `window.chrome.webview`; in a browser there is none and every call here does nothing. Messages are the JSON of
 * BlueChat.Desktop.Core.BridgeMessage: to the host `notify` (title, body, path) and `badge` (count); from the host
 * `navigate` (a path on this server) and `toggleMute`.
 */
export type HostMessage = { type: "navigate"; path: string } | { type: "toggleMute" };

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: "message", listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: "message", listener: (event: { data: unknown }) => void): void;
}

function webview(): WebView | null {
  return (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview ?? null;
}

export const inDesktopApp = (): boolean => webview() !== null;

/** A Windows notification (shown by the app only while its window is not in front). */
export function notifyHost(title: string, body: string, path: string): void {
  webview()?.postMessage(JSON.stringify({ type: "notify", title, body, path }));
}

/** The unread count in the window title and the tray. */
export function badgeHost(count: number): void {
  webview()?.postMessage(JSON.stringify({ type: "badge", count }));
}

/** What the host says; returns the way to stop listening. */
export function onHost(handler: (message: HostMessage) => void): () => void {
  const view = webview();
  if (!view) return () => undefined;
  const listener = (event: { data: unknown }) => {
    const data = typeof event.data === "string" ? safeParse(event.data) : event.data;
    if (!data || typeof data !== "object") return;
    const message = data as { type?: unknown; path?: unknown };
    if (message.type === "toggleMute") handler({ type: "toggleMute" });
    else if (message.type === "navigate" && typeof message.path === "string" && message.path.startsWith("/") && !message.path.startsWith("//")) {
      handler({ type: "navigate", path: message.path });
    }
  };
  view.addEventListener("message", listener);
  return () => view.removeEventListener("message", listener);
}

function safeParse(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}
