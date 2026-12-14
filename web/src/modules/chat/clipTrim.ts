/**
 * Trimming a recorded clip (T-465). A browser cannot cut a WebM file in place, so the clip is played again, silently, and only the part
 * between the two points is recorded into a new file. It takes as long as that part plays (a minute at most).
 */

/** The smallest piece left after trimming, in seconds. */
export const MIN_TRIM_SECONDS = 0.5;

/** Keeps the two points inside the clip, in order, at least half a second apart; null when that is not possible. */
export function trimBounds(from: number, to: number, duration: number): { from: number; to: number } | null {
  const start = Math.max(0, Math.min(from, duration));
  const end = Math.max(0, Math.min(to, duration));
  return end - start >= MIN_TRIM_SECONDS ? { from: start, to: end } : null;
}

type Capturable = HTMLMediaElement & { captureStream?: () => MediaStream; mozCaptureStream?: () => MediaStream };

/** Whether this browser can trim (it needs to capture what a media element plays). */
export function canTrim(): boolean {
  if (typeof document === "undefined" || typeof MediaRecorder === "undefined" || typeof AudioContext === "undefined") return false;
  const probe = document.createElement("video") as Capturable;
  return typeof probe.captureStream === "function" || typeof probe.mozCaptureStream === "function";
}

export async function trimClip(clip: Blob, video: boolean, from: number, to: number): Promise<Blob> {
  const url = URL.createObjectURL(clip);
  const element = document.createElement(video ? "video" : "audio") as Capturable;
  element.src = url;
  element.preload = "auto";
  element.setAttribute("playsinline", "");
  // The sound goes to the recording only, never to the speakers.
  const audio = new AudioContext();
  try {
    await new Promise<void>((resolve, reject) => {
      element.addEventListener("loadedmetadata", () => resolve(), { once: true });
      element.addEventListener("error", () => reject(new Error("clip_unreadable")), { once: true });
    });
    const destination = audio.createMediaStreamDestination();
    audio.createMediaElementSource(element).connect(destination);
    const captured = (element.captureStream ?? element.mozCaptureStream)!.call(element);
    const tracks = [...(video ? captured.getVideoTracks() : []), ...destination.stream.getAudioTracks()];
    const type = clip.type || (video ? "video/webm" : "audio/webm");
    const recorder = MediaRecorder.isTypeSupported?.(type) ? new MediaRecorder(new MediaStream(tracks), { mimeType: type }) : new MediaRecorder(new MediaStream(tracks));
    const chunks: Blob[] = [];
    recorder.ondataavailable = (event) => { if (event.data.size > 0) chunks.push(event.data); };
    const stopped = new Promise<void>((resolve) => { recorder.onstop = () => resolve(); });
    // A recorded WebM often cannot seek: play from the start and record only between the two points.
    let started = false;
    await new Promise<void>((resolve, reject) => {
      const watch = () => {
        const now = element.currentTime;
        if (!started && now >= from) { started = true; recorder.start(250); }
        if (started && (now >= to || element.ended)) { element.pause(); resolve(); return; }
        if (element.ended) { resolve(); return; }
        window.requestAnimationFrame(watch);
      };
      element.play().then(() => window.requestAnimationFrame(watch), reject);
    });
    if (!started) throw new Error("clip_trim_empty"); // the start point was past the end of the clip
    if (recorder.state !== "inactive") recorder.stop();
    await stopped;
    return new Blob(chunks, { type: (recorder.mimeType || type).split(";")[0] });
  } finally {
    void audio.close();
    element.removeAttribute("src");
    URL.revokeObjectURL(url);
  }
}
