import { useEffect, useState } from "react";
import { readDevicePrefs } from "./devicePrefs";

/**
 * Brighten and soften my own camera (T-989, docs/00 D151; Microsoft Support "Manage your device settings in Microsoft Teams", read
 * 2026-12-26: "Turn on Adjust brightness to improve the quality of your video in low light conditions."; "Turn on Soft focus to smooth
 * your appearance for a polished look."). The camera's frames go through a worker (cameraTouchWorker.ts) and come out as a new track:
 * that track is what I see and what is sent. With both off nothing runs and the camera's own track is sent.
 */
export interface Touch { brighten: boolean; soften: boolean }

export const touchPrefs = (): Touch => { const { brighten, soften } = readDevicePrefs(); return { brighten, soften }; };

interface Generator extends MediaStreamTrack { readonly writable: WritableStream<VideoFrame> }
interface FrameStreams {
  MediaStreamTrackProcessor?: new (init: { track: MediaStreamTrack; maxBufferSize?: number }) => { readonly readable: ReadableStream<VideoFrame> };
  MediaStreamTrackGenerator?: new (init: { kind: "video" }) => Generator;
}

/**
 * Browsers that hand a camera's frames to a worker and take them back as a track (Chromium). Elsewhere the choices are not offered and
 * the camera goes out as it is: drawing through a canvas instead would freeze my picture whenever the meeting's tab is in the background.
 */
export function canTouch(): boolean {
  const streams = globalThis as FrameStreams;
  return typeof streams.MediaStreamTrackProcessor === "function" && typeof streams.MediaStreamTrackGenerator === "function"
    && typeof OffscreenCanvas === "function" && typeof Worker === "function";
}

/** One camera track being touched up. The camera itself stays its owner's to stop. */
export class CameraTouch {
  readonly track: MediaStreamTrack;
  private readonly worker: Worker;

  /** @param onFail the browser could not do it after all: the owner goes back to the camera's own track. */
  constructor(camera: MediaStreamTrack, touch: Touch, onFail: () => void) {
    const streams = globalThis as unknown as Required<FrameStreams>;
    this.worker = new Worker(new URL("./cameraTouchWorker.ts", import.meta.url), { type: "module" });
    try {
      // One frame waiting at most: a slow computer sends fewer frames, never late ones.
      const { readable } = new streams.MediaStreamTrackProcessor({ track: camera, maxBufferSize: 1 });
      const generator = new streams.MediaStreamTrackGenerator({ kind: "video" });
      this.track = generator;
      this.worker.onmessage = () => onFail();
      this.worker.onerror = () => onFail();
      this.worker.postMessage({ touch, readable, writable: generator.writable }, [readable, generator.writable] as unknown as Transferable[]);
    } catch (failure) {
      this.worker.terminate();
      throw failure;
    }
  }

  set(touch: Touch): void { this.worker.postMessage({ touch }); }

  stop(): void {
    this.worker.terminate();
    this.track.stop();
  }
}

/** Starts touching up a camera, or null when nothing is asked for or the browser cannot. */
export function touchUp(camera: MediaStreamTrack, touch: Touch, onFail: () => void): CameraTouch | null {
  if ((!touch.brighten && !touch.soften) || !canTouch()) return null;
  try {
    return new CameraTouch(camera, touch, onFail);
  } catch (failure) {
    console.warn("camera touch-up failed", failure);
    return null;
  }
}

/** A camera I am trying out before joining, as the others will see it. */
export function useTouchedCamera(camera: MediaStreamTrack | null, touch: Touch): MediaStreamTrack | null {
  const { brighten, soften } = touch;
  const on = brighten || soften;
  const [touched, setTouched] = useState<{ camera: MediaStreamTrack; by: CameraTouch } | null>(null);
  useEffect(() => {
    if (!camera || !on) return;
    const by = touchUp(camera, { brighten, soften }, () => setTouched(null));
    if (!by) return;
    setTouched({ camera, by });
    return () => { by.stop(); setTouched(null); };
    // A choice changed while one is on goes to the running worker, below.
  }, [camera, on]);
  useEffect(() => { touched?.by.set({ brighten, soften }); }, [touched, brighten, soften]);
  return touched && touched.camera === camera ? touched.by.track : camera;
}

/** The size at which the light is measured. */
export const PROBE = { width: 32, height: 18 } as const;
/** A picture this light on average (0–1, as encoded) is left alone. */
export const WELL_LIT = 0.42;
/** The strongest lift: a black picture (the lens covered) must not turn into bright noise. */
const STRONGEST = 0.5;

/** How light a small RGBA picture is, 0–1; the middle, where the person is, counts up to three times as much as the edges. */
export function lightOf(rgba: ArrayLike<number>, width: number, height: number): number {
  let sum = 0;
  let weights = 0;
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const dx = (x + 0.5) / width - 0.5;
      const dy = (y + 0.5) / height - 0.5;
      const weight = 1 + 2 * Math.max(0, 1 - 2 * Math.hypot(dx, dy));
      const at = (y * width + x) * 4;
      sum += weight * (0.2126 * rgba[at]! + 0.7152 * rgba[at + 1]! + 0.0722 * rgba[at + 2]!) / 255;
      weights += weight;
    }
  }
  return weights ? sum / weights : 0;
}

/** The exponent that lifts a picture this light towards WELL_LIT: 1 leaves it as it is, smaller lifts dark parts more than light ones. */
export function liftFor(light: number): number {
  if (light >= WELL_LIT) return 1;
  return Math.max(STRONGEST, Math.log(WELL_LIT) / Math.log(Math.max(light, 0.001)));
}
