import { afterEach, describe, expect, it, vi } from "vitest";
import { askStartWithWindowsHost, badgeHost, captureProtectionHost, inDesktopApp, micHost, notifyHost, onHost, startWithWindowsHost } from "./bridge";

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
    send({ type: "screenLocked" });
    expect(heard.mock.calls.map((c) => c[0])).toEqual([{ type: "navigate", path: "/teams?team=t" }, { type: "toggleMute" }, { type: "screenLocked" }]);
    stop();
    expect(listeners).toHaveLength(0);
  });

  it("turns auto-start on and off and hears whether the app starts with Windows (T-586)", () => {
    const { view, send } = fakeWebView();
    askStartWithWindowsHost();
    startWithWindowsHost(false);
    expect(view.postMessage.mock.calls.map((c) => JSON.parse(c[0] as string))).toEqual([{ type: "startWithWindowsState" }, { type: "startWithWindows", on: false }]);
    const heard = vi.fn();
    onHost(heard);
    send({ type: "startsWithWindows", on: true });
    expect(heard).toHaveBeenCalledWith({ type: "startsWithWindows", on: true });
  });

  it("asks the app to keep its windows out of screen captures during such a meeting (T-592)", () => {
    const { view } = fakeWebView();
    captureProtectionHost(true);
    captureProtectionHost(false);
    expect(view.postMessage.mock.calls.map((c) => JSON.parse(c[0] as string))).toEqual([{ type: "captureProtection", on: true }, { type: "captureProtection", on: false }]);
  });

  it("shows my microphone on the taskbar during a call and hears what was chosen there (T-1026)", () => {
    const { view, send } = fakeWebView();
    micHost(false);
    micHost(null);
    expect(view.postMessage.mock.calls.map((c) => JSON.parse(c[0] as string))).toEqual([{ type: "mic", on: false }, { type: "micEnd" }]);
    const heard = vi.fn();
    onHost(heard);
    send({ type: "mic", on: true });
    expect(heard).toHaveBeenCalledWith({ type: "mic", on: true });
  });
});
