/// <reference lib="webworker" />
import type { Touch } from "./cameraTouch";
import { Softener, brighten, liftFor, lightOf, type Picture } from "./cameraTouchPixels";

/**
 * Touches up a camera's frames (T-989, docs/00 D151). Being fed by the camera and not by timers or animation frames, it does not depend
 * on the meeting's tab being in front. Anything that goes wrong lets the frames through as they came.
 */

let buffer = new Uint8Array(0);
async function pictureOf(frame: VideoFrame): Promise<Picture> {
  if (frame.format !== "I420" && frame.format !== "NV12") throw new Error(`camera frames as ${frame.format}`);
  const size = frame.allocationSize();
  if (buffer.byteLength < size) buffer = new Uint8Array(size);
  const planes = await frame.copyTo(buffer);
  return { data: buffer, planes, width: frame.visibleRect!.width, height: frame.visibleRect!.height, fullRange: frame.colorSpace.fullRange === true };
}

/** The touched picture as a frame like the one it came from: its time, colours and, on a phone held sideways, its turn. */
function frameOf(picture: Picture, from: VideoFrame): VideoFrame {
  const { rotation, flip } = from as VideoFrame & { rotation?: number; flip?: boolean };
  return new VideoFrame(picture.data, { format: from.format!, codedWidth: picture.width, codedHeight: picture.height, layout: picture.planes, timestamp: from.timestamp,
    ...(from.duration === null ? {} : { duration: from.duration }), colorSpace: from.colorSpace.toJSON(),
    ...(rotation || flip ? { rotation, flip } : { displayWidth: from.displayWidth, displayHeight: from.displayHeight }) } as VideoFrameBufferInit);
}

let touch: Touch = { brighten: false, soften: false };
const softener = new Softener();
/** The light is measured a few times a second and followed slowly, so the picture does not flicker when a hand goes past. */
const MEASURE_EVERY = 8;
let frames = 0;
let target = 1;
let lift: number | null = null;

async function touched(frame: VideoFrame): Promise<VideoFrame> {
  if (!touch.brighten) lift = null;
  const measure = touch.brighten && (lift === null || frames++ % MEASURE_EVERY === 0);
  let picture: Picture | null = null;
  if (measure) {
    picture = await pictureOf(frame);
    target = liftFor(lightOf(picture));
  }
  if (touch.brighten) lift = lift === null ? target : lift + (target - lift) * 0.06;
  // Well lit and not softened: the camera's own frame goes on, untouched.
  const lifts = lift !== null && lift < 0.985;
  if (!lifts && !touch.soften) return frame;
  picture ??= await pictureOf(frame);
  if (touch.soften) softener.soften(picture);
  if (lifts) brighten(picture, lift!);
  return frameOf(picture, frame);
}

async function run(readable: ReadableStream<VideoFrame>, writable: WritableStream<VideoFrame>): Promise<void> {
  const reader = readable.getReader();
  const writer = writable.getWriter();
  let broken = false;
  for (;;) {
    const { value: frame, done } = await reader.read();
    if (done) break;
    let out = frame;
    if (!broken) {
      try {
        out = await touched(frame);
      } catch (failure) {
        console.warn("camera touch-up failed", failure);
        broken = true;
        self.postMessage("failed");
      }
    }
    if (out !== frame) frame.close();
    await writer.write(out);
  }
  await writer.close();
}

self.onmessage = (event: MessageEvent<{ touch: Touch; readable?: ReadableStream<VideoFrame>; writable?: WritableStream<VideoFrame> }>) => {
  touch = event.data.touch;
  const { readable, writable } = event.data;
  if (readable && writable) void run(readable, writable).catch(() => undefined); // the camera or the call ended
};
