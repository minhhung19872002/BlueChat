import { act, cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallConnection, CallSnapshot } from "./callConnection";
import type { CallWatermark } from "./Watermark";

vi.mock("./CallProvider", () => ({ useCalls: () => ({ start: vi.fn() }) }));
const { CallView } = await import("./CallView");

const track = (id: string) => ({ id, kind: "video", getSettings: () => ({ width: 1920, height: 1080 }) }) as unknown as MediaStreamTrack;
const annScreen = track("ann-screen");
const bobScreen = track("bob-screen");
const base: CallSnapshot = {
  state: "connected", participants: [{ id: "ann", name: "Ann" }, { id: "bob", name: "Bob" }], video: new Map([["screen:ann", annScreen], ["screen:bob", bobScreen]]),
  audio: [], speaker: null, micOn: true, cameraOn: false, error: null, sharing: ["ann"], sharingScreen: false, sharingSound: false, onHold: false, held: [],
  permissions: null, mutedByOthers: false, closedReason: null, hands: [], reactions: [], states: {}, spotlight: null, annotation: null, marks: [], onScreen: null,
  quality: null, talkingWhileMuted: false, deviceProblem: null, recording: false,
};
const setView = vi.fn();
const setMic = vi.fn();
const connection = { localStream: null, selfId: "me", setView, setMic, setHand: vi.fn(), mark: vi.fn(), clearMarks: vi.fn() } as unknown as CallConnection;

/** A browser window: its own document, closed by close(), telling whoever listens to it. */
function popup() {
  const listeners = new Map<string, Set<(event: Event) => void>>();
  const frame = document.body.appendChild(document.createElement("iframe"));
  const win = {
    document: frame.contentDocument!, closed: false,
    addEventListener: (type: string, listener: (event: Event) => void) => { (listeners.get(type) ?? listeners.set(type, new Set()).get(type)!).add(listener); },
    removeEventListener: (type: string, listener: (event: Event) => void) => { listeners.get(type)?.delete(listener); },
    close: vi.fn(() => { win.closed = true; }),
    fire: (event: Event) => { [...(listeners.get(event.type) ?? [])].forEach((listener) => listener(event)); },
  };
  return win;
}
let windows: ReturnType<typeof popup>[] = [];
const view = (change: Partial<CallSnapshot> = {}, watermark: CallWatermark | null = null, permissions = 7) => <CallView snapshot={{ ...base, ...change }} connection={connection}
  callId="c1" watermark={watermark} permissions={permissions} onHangUp={() => undefined} />;
const openOf = (name: string) => screen.getByRole("button", { name: `Open ${name}'s screen in a new window` });
const inside = (index: number) => within(windows[index]!.document.body);
const lastView = () => setView.mock.calls.at(-1)![0] as { screens: string[]; tiles: string[]; layers: number[] };
const pictures = (label: string) => screen.queryAllByLabelText(label).filter((e) => e.tagName === "VIDEO");

beforeEach(() => {
  windows = [];
  vi.spyOn(window, "open").mockImplementation(() => { const win = popup(); windows.push(win); return win as unknown as Window; });
  vi.stubGlobal("MediaStream", class { constructor(readonly tracks: MediaStreamTrack[]) {} });
});
afterEach(() => { cleanup(); document.querySelectorAll("iframe").forEach((frame) => frame.remove()); vi.restoreAllMocks(); vi.unstubAllGlobals(); setView.mockClear(); setMic.mockClear(); localStorage.clear(); });

describe("shared content in its own window (T-984)", () => {
  it("plays the received track there, once, and leaves the meeting window to the people", () => {
    render(view());
    const before = lastView();
    expect(before.screens).toEqual(["ann"]);
    fireEvent.click(openOf("Ann"));
    const video = inside(0).getByLabelText("Ann's screen", { selector: "video" }) as HTMLVideoElement;
    expect((video.srcObject as unknown as { tracks: MediaStreamTrack[] }).tracks).toEqual([annScreen]);
    expect(pictures("Ann's screen")).toHaveLength(0);
    expect(screen.getByText("Ann's screen is open in its own window.")).toBeTruthy();
    // Still one stream for the screen, full size; the people get the bigger pictures of a window without content.
    expect(lastView()).toEqual({ screens: ["ann"], tiles: ["ann", "bob"], layers: [2, 1, 1] });
    expect(before.layers).toEqual([2, 0, 0]);
  });

  it("comes back when the window is closed, by its own button and from the meeting window", () => {
    render(view());
    fireEvent.click(openOf("Ann"));
    act(() => windows[0]!.fire(new Event("pagehide")));
    expect(pictures("Ann's screen")).toHaveLength(1);
    expect(document.activeElement).toBe(openOf("Ann"));
    fireEvent.click(openOf("Ann"));
    fireEvent.click(inside(1).getByRole("button", { name: "Show it in the meeting window" }));
    expect(windows[1]!.close).toHaveBeenCalled();
    fireEvent.click(openOf("Ann"));
    fireEvent.click(screen.getByRole("button", { name: "Show it in the meeting window" }));
    expect(windows[2]!.close).toHaveBeenCalled();
    expect(pictures("Ann's screen")).toHaveLength(1);
  });

  it("closes when the share ends or someone else takes over, whose screen shows in the meeting window", () => {
    const { rerender } = render(view());
    fireEvent.click(openOf("Ann"));
    rerender(view({ sharing: ["bob"] }));
    expect(windows[0]!.close).toHaveBeenCalled();
    expect(pictures("Bob's screen")).toHaveLength(1);
    expect(lastView().screens).toEqual(["bob"]);
    // Ann shares again: in the meeting window, until I open it again.
    rerender(view({ sharing: ["ann"] }));
    expect(pictures("Ann's screen")).toHaveLength(1);
    expect(windows).toHaveLength(1);
  });

  it("closes when I leave the call and when the page is reloaded", () => {
    const { unmount } = render(view());
    fireEvent.click(openOf("Ann"));
    act(() => { window.dispatchEvent(new Event("pagehide")); });
    expect(windows[0]!.close).toHaveBeenCalledTimes(1);
    windows[0]!.closed = false;
    unmount();
    expect(windows[0]!.close).toHaveBeenCalledTimes(2);
  });

  it("takes one of two shared screens, or both, each to a window of its own", () => {
    render(view({ sharing: ["ann", "bob"] }));
    fireEvent.click(openOf("Ann"));
    expect(pictures("Bob's screen")).toHaveLength(1);
    expect(screen.queryByRole("button", { name: "Show both screens" })).toBeNull();
    expect(lastView().screens).toEqual(["ann", "bob"]);
    fireEvent.click(openOf("Bob"));
    expect(pictures("Bob's screen")).toHaveLength(0);
    expect(inside(1).getByLabelText("Bob's screen", { selector: "video" })).toBeTruthy();
    act(() => windows[0]!.fire(new Event("pagehide")));
    expect(pictures("Ann's screen")).toHaveLength(1);
    expect(windows[1]!.close).not.toHaveBeenCalled();
  });

  it("says so when the browser blocks the window, and keeps the content where it is", () => {
    vi.mocked(window.open).mockReturnValue(null);
    render(view());
    fireEvent.click(openOf("Ann"));
    expect(screen.getByRole("alert").textContent).toContain("Your browser blocked the new window.");
    expect(pictures("Ann's screen")).toHaveLength(1);
  });

  it("keeps the meeting's watermark and the marks over the picture there", () => {
    render(view({ annotation: "ann" }, { sharedContent: true, video: false, text: "me@example.test" }, 31 | 2048 | 4096));
    fireEvent.click(openOf("Ann"));
    expect(windows[0]!.document.querySelector("[data-watermark='me@example.test']")).toBeTruthy();
    expect(windows[0]!.document.querySelector(".bc-marks")).toBeTruthy();
  });

  it("zooms with its own buttons and keys, and hears the call's mute key", () => {
    render(view());
    fireEvent.click(openOf("Ann"));
    fireEvent.click(inside(0).getByRole("button", { name: "Zoom in" }));
    expect(inside(0).getByText("150%")).toBeTruthy();
    act(() => windows[0]!.fire(new KeyboardEvent("keydown", { code: "Digit0", altKey: true, shiftKey: true })));
    expect(inside(0).getByText("100%")).toBeTruthy();
    const mute = new KeyboardEvent("keydown", { code: "KeyM", ctrlKey: true, shiftKey: true, cancelable: true });
    act(() => windows[0]!.fire(mute));
    expect(setMic).toHaveBeenCalledWith(false);
    expect(mute.defaultPrevented).toBe(true);
  });

  it("is not offered on a phone or in a Windows app that cannot open it", () => {
    vi.stubGlobal("matchMedia", (query: string) => ({ matches: query.includes("coarse") }));
    const { unmount } = render(view());
    expect(screen.queryByRole("button", { name: /in a new window/ })).toBeNull();
    unmount();
    vi.stubGlobal("matchMedia", () => ({ matches: false }));
    vi.stubGlobal("chrome", { webview: { postMessage: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn() } });
    const old = render(view());
    expect(screen.queryByRole("button", { name: /in a new window/ })).toBeNull();
    old.unmount();
    // Since 1.11.0 the app says that it can.
    vi.stubGlobal("bluechatHost", { drawnWindows: true });
    render(view());
    expect(screen.getByRole("button", { name: /in a new window/ })).toBeTruthy();
  });
});
