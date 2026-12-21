/** How many frames the trim bar shows (T-859). */
export const FILMSTRIP_FRAMES = 8;
const FRAME_WIDTH = 96;
const STEP_MS = 3000;

/** Waits for one event of the element, or fails after a while so a clip that never seeks leaves the bar plain. */
function once(target: HTMLMediaElement, name: string): Promise<void> {
  return new Promise((resolve, reject) => {
    const timer = window.setTimeout(() => { target.removeEventListener(name, done); reject(new Error(`no ${name}`)); }, STEP_MS);
    function done() { window.clearTimeout(timer); resolve(); }
    target.addEventListener(name, done, { once: true });
  });
}

/**
 * Frames along a recorded video clip for the trim bar (T-859): a hidden copy of the clip seeks to the middle of each of `count` equal
 * parts and each frame is drawn small. Nothing leaves the device.
 */
export async function filmstrip(url: string, seconds: number, count = FILMSTRIP_FRAMES,
  create: () => HTMLVideoElement = () => document.createElement("video")): Promise<string[]> {
  const video = create();
  video.muted = true;
  video.preload = "auto";
  const loaded = once(video, "loadeddata");
  video.src = url;
  try {
    await loaded;
    const height = Math.max(1, Math.round(FRAME_WIDTH * (video.videoHeight || 9) / (video.videoWidth || 16)));
    const canvas = document.createElement("canvas");
    canvas.width = FRAME_WIDTH;
    canvas.height = height;
    const context = canvas.getContext("2d");
    if (!context) return [];
    const frames: string[] = [];
    for (let index = 0; index < count; index++) {
      const seeked = once(video, "seeked");
      video.currentTime = ((index + 0.5) * seconds) / count;
      await seeked;
      context.drawImage(video, 0, 0, FRAME_WIDTH, height);
      frames.push(canvas.toDataURL("image/jpeg", 0.6));
    }
    return frames;
  } finally {
    video.removeAttribute("src");
    video.load();
  }
}
