import { afterEach, describe, expect, it, vi } from "vitest";
import { badgeHost, inDesktopApp, notifyHost, onHost } from "./bridge";

type Listener = (event: { data: unknown }) => void;

function fakeWebView() {
  const listeners: Listener[] = [];
  const view = { postMessage: vi.fn(), addEventListener: (_: string, l: Listener) => listeners.push(l), removeEventListener: (_: string, l: Listener) => listeners.splice(listeners.indexOf(l), 1) };
  (window as unknown as { chrome?: unknown }).chrome = { webview: view };
  return { view, send: (data: unknown) => listeners.forEach((l) => l({ data })), listeners };
}

afterEach(() => { delete (window as unknown as { chrome?: unknown }).chrome; });

describe("desktop bridge (docs/00 D69)", () => {
  it("does nothing in a browser", () => {
    expect(inDesktopApp()).toBe(false);
    notifyHost("a", "b", "/chat");
    expect(onHost(() => undefined)).toBeTypeOf("function");
  });

  it("sends notifications and the badge to the host and hears navigate and toggleMute, only server paths", () => {
    const { view, send, listeners } = fakeWebView();
    expect(inDesktopApp()).toBe(true);
    notifyHost("Lan", "hello", "/chat?c=1");
    badgeHost(3);
    expect(view.postMessage.mock.calls.map((c) => JSON.parse(c[0] as string))).toEqual([
      { type: "notify", title: "Lan", body: "hello", path: "/chat?c=1" }, { type: "badge", count: 3 }]);
    const heard = vi.fn();
    const stop = onHost(heard);
    send({ type: "navigate", path: "/teams?team=t" });
    send(JSON.stringify({ type: "toggleMute" }));
    send({ type: "navigate", path: "//evil.example/" });
    send({ type: "navigate", path: "https://evil.example/" });
    send("not json");
    expect(heard.mock.calls.map((c) => c[0])).toEqual([{ type: "navigate", path: "/teams?team=t" }, { type: "toggleMute" }]);
    stop();
    expect(listeners).toHaveLength(0);
  });
});
