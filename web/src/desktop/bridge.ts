/**
 * The desktop app's bridge (spec Phase 13, docs/00 D69). Inside the Windows app the page runs in WebView2, which gives it
 * `window.chrome.webview`; in a browser there is none and every call here does nothing. Messages are the JSON of
 * BlueChat.Desktop.Core.BridgeMessage: to the host `notify` (title, body, path), `badge` (count) and `keepOnTop`; from the host
 * `navigate` (a path on this server), `toggleMute`, `keptOnTop` (whether the window is pinned on top, T-469) and `screenLocked`
 * (Windows was locked, T-681), `windowsQuiet` (its "Do not disturb", T-909) and `reply` (what the person wrote in a chat message's notification, T-902).
 * The microphone of a call here, for Windows' taskbar (T-1026): `mic` (on) and `micEnd` to the host, `mic` (as chosen there) from it.
 * `windowHidden` from the host when this page's window goes out of sight or comes back, `showWindow` to it to bring it back (T-1034).
 * An incoming call (T-945): `ring` and `ringEnd` to the host, `ringAnswer` from it, or `ringReply` with the words it is declined with (T-1036).
 */
export type HostMessage = { type: "navigate"; path: string } | { type: "toggleMute" } | { type: "mic"; on: boolean } | { type: "keptOnTop"; on: boolean }
  | { type: "startsWithWindows"; on: boolean } | { type: "screenLocked" }
  | { type: "windowsQuiet"; on: boolean } | { type: "reply"; chat: string; body: string }
  | { type: "windowHidden"; on: boolean }
  | { type: "ringAnswer"; call: string; answer: "decline" | "audio" | "video" }
  | { type: "ringReply"; call: string; body: string };

/** "Turn off my camera and mic when my screen locks" (T-681), a choice of this device's app. */
export const LOCK_OFF_KEY = "bc.desktop.lockOff";
export const offWhenLocked = () => localStorage.getItem(LOCK_OFF_KEY) === "on";

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: "message", listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: "message", listener: (event: { data: unknown }) => void): void;
}

function webview(): WebView | null {
  return (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview ?? null;
}

export const inDesktopApp = (): boolean => webview() !== null;

/** Whether this page may open an empty window and draw into it (T-984): in a browser always, in the app since 1.11.0, which says so (DrawnForm.cs). */
export const canDrawWindows = (): boolean =>
  !inDesktopApp() || (window as unknown as { bluechatHost?: { drawnWindows?: unknown } }).bluechatHost?.drawnWindows === true;

/** Whether the app keeps the small window of a call on top (T-1034): since 1.11.0, which says so (DrawnForm.cs). */
export const hostKeepsCallOnTop = (): boolean =>
  inDesktopApp() && (window as unknown as { bluechatHost?: { topWindow?: unknown } }).bluechatHost?.topWindow === true;

/** Brings this page's window back in front (T-1034). */
export function showWindowHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "showWindow" }));
}

/** A notification of the app (shown only while its window is not in front); with `chat`, it can be answered in place (T-902). */
export function notifyHost(title: string, body: string, path: string, chat?: string): void {
  webview()?.postMessage(JSON.stringify({ type: "notify", title, body, path, ...(chat ? { chat } : {}) }));
}

/** An incoming call (T-945), shown on a card while the app's window is not in front; `buttons`: decline, answer, answer with video;
 * `replies`: the words of "reply with a message", then the ready-made ones (T-1036). */
export function ringHost(call: string, title: string, body: string, buttons: string[], replies: string[]): void {
  webview()?.postMessage(JSON.stringify({ type: "ring", call, title, body, buttons, replies }));
}

/** It rings no more: answered, declined or over. */
export function ringEndHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "ringEnd" }));
}

/** Ctrl+Shift+T (T-410): the window on top of others, or no longer, as the tray's "Keep window on top" (T-318). */
export function toggleKeepOnTopHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "keepOnTop" }));
}

/** Asks the host whether the window is pinned; it answers with `keptOnTop` (T-469). */
export function askKeptOnTopHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "keepOnTopState" }));
}

/** Auto-start (T-586): the app starts with Windows, or no longer; the host answers with `startsWithWindows`. */
export function startWithWindowsHost(on: boolean): void {
  webview()?.postMessage(JSON.stringify({ type: "startWithWindows", on }));
}

/** Asks the host whether the app starts with Windows; it answers with `startsWithWindows`. */
export function askStartWithWindowsHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "startWithWindowsState" }));
}

/** A meeting that prevents screen captures is open, or no longer (T-592): the app keeps its windows out of screenshots. */
export function captureProtectionHost(on: boolean): void {
  webview()?.postMessage(JSON.stringify({ type: "captureProtection", on }));
}

/** My microphone in the call this window has, shown on Windows' taskbar (T-1026); null once I am in none here. */
export function micHost(on: boolean | null): void {
  webview()?.postMessage(JSON.stringify(on === null ? { type: "micEnd" } : { type: "mic", on }));
}

/** The language the person's web app shows, so the desktop app's own words follow it (English until one is chosen). */
export function languageHost(language: string): void {
  webview()?.postMessage(JSON.stringify({ type: "language", language }));
}

/** The unread count in the window title and the tray. */
export function badgeHost(count: number): void {
  webview()?.postMessage(JSON.stringify({ type: "badge", count }));
}

/** The corner the app's notifications show in and whether they are compact (T-903). */
export function bannersHost(corner: string, compact: boolean): void {
  webview()?.postMessage(JSON.stringify({ type: "banners", corner, on: compact }));
}

/** Asks whether Windows' "Do not disturb" is on (T-909): answered with `windowsQuiet`, now and at each change. */
export function askWindowsQuietHost(): void {
  webview()?.postMessage(JSON.stringify({ type: "windowsQuietState" }));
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
    else if (message.type === "mic") handler({ type: "mic", on: (data as { on?: unknown }).on === true });
    else if (message.type === "screenLocked") handler({ type: "screenLocked" });
    else if (message.type === "keptOnTop") handler({ type: "keptOnTop", on: (data as { on?: unknown }).on === true });
    else if (message.type === "startsWithWindows") handler({ type: "startsWithWindows", on: (data as { on?: unknown }).on === true });
    else if (message.type === "windowHidden") handler({ type: "windowHidden", on: (data as { on?: unknown }).on === true });
    else if (message.type === "windowsQuiet") handler({ type: "windowsQuiet", on: (data as { on?: unknown }).on === true });
    else if (message.type === "reply") {
      const { chat, body } = data as { chat?: unknown; body?: unknown };
      if (typeof chat === "string" && typeof body === "string" && body.trim()) handler({ type: "reply", chat, body });
    } else if (message.type === "ringAnswer") {
      const { call, body } = data as { call?: unknown; body?: unknown };
      if (typeof call === "string" && (body === "decline" || body === "audio" || body === "video")) handler({ type: "ringAnswer", call, answer: body });
    } else if (message.type === "ringReply") {
      const { call, body } = data as { call?: unknown; body?: unknown };
      if (typeof call === "string" && typeof body === "string" && body.trim()) handler({ type: "ringReply", call, body: body.trim() });
    } else if (message.type === "navigate" && typeof message.path === "string" && message.path.startsWith("/") && !message.path.startsWith("//")) {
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
