import { afterEach, describe, expect, it, vi } from "vitest";
import { filmstrip } from "./clipFilmstrip";

/** A stand-in video that loads at once and reports each seek. */
function fakeVideo() {
  const listeners = new Map<string, () => void>();
  const seeks: number[] = [];
  const video = {
    muted: false, preload: "", videoWidth: 640, videoHeight: 360,
    addEventListener: (name: string, fn: () => void) => { listeners.set(name, fn); },
    removeEventListener: (name: string) => { listeners.delete(name); },
    removeAttribute: () => undefined, load: () => undefined,
    set src(_url: string) { queueMicrotask(() => listeners.get("loadeddata")?.()); },
    set currentTime(value: number) { seeks.push(value); queueMicrotask(() => listeners.get("seeked")?.()); },
  };
  return { video: video as unknown as HTMLVideoElement, seeks };
}

afterEach(() => vi.restoreAllMocks());

describe("clip filmstrip (T-859)", () => {
  it("draws one frame from the middle of each equal part of the clip", async () => {
    const drawn: number[][] = [];
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue({ drawImage: (...args: number[]) => drawn.push(args.slice(1)) } as never);
    let n = 0;
    vi.spyOn(HTMLCanvasElement.prototype, "toDataURL").mockImplementation(() => `data:image/jpeg;base64,${n++}`);
    const { video, seeks } = fakeVideo();
    const frames = await filmstrip("blob:clip", 8, 4, () => video);
    expect(seeks).toEqual([1, 3, 5, 7]);
    expect(frames).toEqual(["data:image/jpeg;base64,0", "data:image/jpeg;base64,1", "data:image/jpeg;base64,2", "data:image/jpeg;base64,3"]);
    expect(drawn[0]).toEqual([0, 0, 96, 54]);
  });

  it("gives no frames where the page cannot draw", async () => {
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue(null);
    expect(await filmstrip("blob:clip", 8, 4, () => fakeVideo().video)).toEqual([]);
  });
});
