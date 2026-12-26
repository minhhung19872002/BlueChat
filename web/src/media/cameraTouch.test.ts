import { act, renderHook } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { CallConnection } from "./callConnection";
import { PROBE, WELL_LIT, canTouch, liftFor, lightOf, touchUp, useTouchedCamera } from "./cameraTouch";
import { readDevicePrefs, saveDevicePrefs } from "./devicePrefs";

const camera = (name = "camera") => ({ kind: "video", name, stop: vi.fn(), onended: null }) as unknown as MediaStreamTrack;
const picture = (shade: (x: number, y: number) => number) => {
  const rgba = new Uint8ClampedArray(PROBE.width * PROBE.height * 4);
  for (let i = 0; i < PROBE.width * PROBE.height; i++) rgba.fill(shade(i % PROBE.width, Math.floor(i / PROBE.width)), i * 4, i * 4 + 3);
  return rgba;
};

class FakeWorker {
  static all: FakeWorker[] = [];
  onmessage: (() => void) | null = null;
  onerror: (() => void) | null = null;
  sent: { touch: unknown }[] = [];
  terminate = vi.fn();
  constructor() { FakeWorker.all.push(this); }
  postMessage(message: { touch: unknown }) { this.sent.push(message); }
}
/** jsdom has no camera frames: the browser's side of it, standing still. */
function browserCan() {
  vi.stubGlobal("MediaStreamTrackProcessor", class { readable = {}; });
  vi.stubGlobal("MediaStreamTrackGenerator", class { kind = "video"; writable = {}; stop = vi.fn(); });
  vi.stubGlobal("OffscreenCanvas", class {});
  vi.stubGlobal("Worker", FakeWorker);
}
beforeEach(() => { FakeWorker.all = []; });
afterEach(() => { vi.unstubAllGlobals(); localStorage.clear(); });

describe("how much to brighten (T-989)", () => {
  it("measures the picture, the middle counting more than the edges", () => {
    expect(lightOf(picture(() => 255), PROBE.width, PROBE.height)).toBeCloseTo(1);
    expect(lightOf(picture(() => 0), PROBE.width, PROBE.height)).toBe(0);
    const middle = (x: number, y: number) => Math.abs(x - 15.5) < 8 && Math.abs(y - 8.5) < 5;
    const face = lightOf(picture((x, y) => middle(x, y) ? 200 : 40), PROBE.width, PROBE.height);
    const window = lightOf(picture((x, y) => middle(x, y) ? 40 : 200), PROBE.width, PROBE.height);
    const plain = (160 / 576 * 200 + 416 / 576 * 40) / 255;
    expect(face).toBeGreaterThan(plain + 0.05);
    expect(window).toBeLessThan((160 / 576 * 40 + 416 / 576 * 200) / 255 - 0.05);
  });

  it("leaves a well lit picture alone, lifts a dark one towards it, and stops before noise", () => {
    expect(liftFor(WELL_LIT)).toBe(1);
    expect(liftFor(0.8)).toBe(1);
    expect(0.3 ** liftFor(0.3)).toBeCloseTo(WELL_LIT);
    expect(liftFor(0.41)).toBeGreaterThan(0.95);
    expect(liftFor(0)).toBe(0.5);
  });
});

describe("touching up my camera (T-989)", () => {
  it("runs nothing with both off, or where the browser cannot", () => {
    const track = camera();
    expect(canTouch()).toBe(false);
    expect(touchUp(track, { brighten: true, soften: true }, vi.fn())).toBeNull();
    browserCan();
    expect(canTouch()).toBe(true);
    expect(touchUp(track, { brighten: false, soften: false }, vi.fn())).toBeNull();
    expect(FakeWorker.all).toHaveLength(0);
  });

  it("shows the touched camera while trying it out, one worker for both choices, and leaves the camera itself open", () => {
    browserCan();
    const track = camera();
    const hook = renderHook(({ brighten, soften }) => useTouchedCamera(track, { brighten, soften }), { initialProps: { brighten: false, soften: false } });
    expect(hook.result.current).toBe(track);
    hook.rerender({ brighten: true, soften: false });
    const touched = hook.result.current;
    expect(touched).not.toBe(track);
    hook.rerender({ brighten: true, soften: true });
    expect(hook.result.current).toBe(touched);
    expect(FakeWorker.all).toHaveLength(1);
    expect(FakeWorker.all[0]!.sent.at(-1)!.touch).toEqual({ brighten: true, soften: true });
    act(() => FakeWorker.all[0]!.onmessage?.());
    expect(hook.result.current).toBe(track);
    hook.unmount();
    expect(FakeWorker.all[0]!.terminate).toHaveBeenCalled();
    expect(track.stop).not.toHaveBeenCalled();
  });
});

describe("my camera in the call (T-989)", () => {
  function inCall(first: MediaStreamTrack) {
    const tracks: MediaStreamTrack[] = [first];
    const media = { getTracks: () => tracks, getAudioTracks: () => [], addTrack: (t: MediaStreamTrack) => tracks.push(t),
      removeTrack: (t: MediaStreamTrack) => { if (tracks.includes(t)) tracks.splice(tracks.indexOf(t), 1); } };
    const replaceTrack = vi.fn((_t: MediaStreamTrack | null) => Promise.resolve());
    const connection = Object.create(CallConnection.prototype) as CallConnection;
    const inside = Object.assign(connection, { snapshot: { deviceProblem: null }, listeners: new Set(), media, plan: { camera: {} }, cameraSender: { replaceTrack },
      camera: null, openedCamera: null, touch: null }) as unknown as { takeCamera: (t: MediaStreamTrack | null) => void; snapshot: { deviceProblem: string | null } };
    inside.takeCamera(first);
    return { connection, tracks, replaceTrack, inside };
  }

  it("sends the touched picture and shows me the same, keeps it through a camera change, and goes back when off", async () => {
    browserCan();
    const [first, second] = [camera("first"), camera("second")];
    const { connection, tracks, replaceTrack } = inCall(first);
    expect(tracks).toEqual([first]);
    await connection.setTouch({ brighten: true, soften: true });
    expect(readDevicePrefs()).toMatchObject({ brighten: true, soften: true });
    const touched = replaceTrack.mock.lastCall![0]!;
    expect(touched).not.toBe(first);
    expect(tracks).toEqual([touched]);
    expect(first.stop).not.toHaveBeenCalled();
    await connection.setTouch({ brighten: false, soften: true });
    expect(replaceTrack).toHaveBeenCalledTimes(1);

    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: () => Promise.resolve({ getVideoTracks: () => [second] }) } });
    await connection.useCamera("cam-2");
    expect(first.stop).toHaveBeenCalled();
    expect(FakeWorker.all[0]!.terminate).toHaveBeenCalled();
    expect(tracks).toEqual([replaceTrack.mock.lastCall![0]]);
    expect(tracks[0]).not.toBe(second);

    await connection.setTouch({ brighten: false, soften: false });
    expect(tracks).toEqual([second]);
    expect(replaceTrack).toHaveBeenLastCalledWith(second);
    expect(second.stop).not.toHaveBeenCalled();
    expect(FakeWorker.all.every((w) => w.terminate.mock.calls.length > 0)).toBe(true);
  });

  it("sends the camera as it is when the browser fails at it", () => {
    browserCan();
    saveDevicePrefs({ brighten: true });
    const first = camera();
    const { tracks, replaceTrack } = inCall(first);
    expect(tracks[0]).not.toBe(first);
    FakeWorker.all[0]!.onmessage?.();
    expect(tracks).toEqual([first]);
    expect(replaceTrack).toHaveBeenLastCalledWith(first);
    expect(FakeWorker.all).toHaveLength(1);
  });

  it("says so when a camera chosen during the call stops working (BUG-310)", async () => {
    const [first, second] = [camera("first"), camera("second")];
    const { connection, inside } = inCall(first);
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: () => Promise.resolve({ getVideoTracks: () => [second] }) } });
    await connection.useCamera("cam-2");
    second.onended?.(new Event("ended"));
    expect(inside.snapshot.deviceProblem).toBe("camera");
  });
});
