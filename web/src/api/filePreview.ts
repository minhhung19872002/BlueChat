import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import { ApiError } from "./errors";
import { fileObjectUrl } from "./tus";

/** Longest side of the picture kept for an image or video (T-924): twice what a chat shows, for sharp screens. */
const MAX_SIDE = 960;
const MAX_BYTES = 256 * 1024;
/** An image this light is its own preview. */
const LIGHT_BYTES = 200 * 1024;
const VIDEO_WAIT_MS = 4000;

/** Pictures a browser draws as they are; GIF and WebP may move, so they are always shown themselves. */
const STILLS = new Set(["image/png", "image/jpeg", "image/bmp", "image/avif"]);

const toBlob = (canvas: HTMLCanvasElement, type: string) => new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, type, 0.8));

/** Draws a source small, as WebP, or as JPEG on white where the browser writes no WebP; null when it cannot. */
async function draw(source: CanvasImageSource, width: number, height: number): Promise<Blob | null> {
  const scale = Math.min(1, MAX_SIDE / Math.max(width, height));
  const canvas = document.createElement("canvas");
  canvas.width = Math.max(1, Math.round(width * scale));
  canvas.height = Math.max(1, Math.round(height * scale));
  const context = canvas.getContext("2d");
  if (!context) return null;
  context.drawImage(source, 0, 0, canvas.width, canvas.height);
  let made = await toBlob(canvas, "image/webp");
  if (made?.type !== "image/webp") {
    context.globalCompositeOperation = "destination-over";
    context.fillStyle = "#fff";
    context.fillRect(0, 0, canvas.width, canvas.height);
    made = await toBlob(canvas, "image/jpeg");
  }
  return made && made.size <= MAX_BYTES ? made : null;
}

/** A frame from the start of a video, or null when the browser cannot play it or takes too long. */
async function videoFrame(file: File): Promise<Blob | null> {
  const url = URL.createObjectURL(file);
  const video = document.createElement("video");
  video.muted = true;
  video.preload = "auto";
  const event = (name: string) => new Promise<void>((resolve, reject) => {
    const timer = window.setTimeout(() => reject(new Error(`no ${name}`)), VIDEO_WAIT_MS);
    video.addEventListener(name, () => { window.clearTimeout(timer); resolve(); }, { once: true });
    video.addEventListener("error", () => { window.clearTimeout(timer); reject(new Error("no video")); }, { once: true });
  });
  try {
    const loaded = event("loadeddata");
    video.src = url;
    await loaded;
    const seeked = event("seeked");
    // The very first frame is often black.
    video.currentTime = Math.min(1, (Number.isFinite(video.duration) ? video.duration : 1) / 4);
    await seeked;
    return video.videoWidth > 0 ? await draw(video, video.videoWidth, video.videoHeight) : null;
  } finally {
    video.removeAttribute("src");
    URL.revokeObjectURL(url);
  }
}

/** The small picture to keep with a file being uploaded; null when it needs none or none can be made. Never fails. */
export async function makePreview(file: File): Promise<Blob | null> {
  try {
    if (file.type.startsWith("video/")) return await videoFrame(file);
    if (!STILLS.has(file.type) || file.size <= LIGHT_BYTES || typeof createImageBitmap !== "function") return null;
    const bitmap = await createImageBitmap(file);
    try { return await draw(bitmap, bitmap.width, bitmap.height); } finally { bitmap.close(); }
  } catch {
    return null;
  }
}

/** The picture of an image or video as an object URL; fails where there is none (a video from before, a very large image). */
export async function previewUrl(fileId: string): Promise<string> {
  const response = await fetch(`${config().apiUrl}/api/v1/files/${fileId}/preview`, { headers: sessionHeaders() });
  if (!response.ok) throw new ApiError(response.status, `http_${response.status}`, response.statusText);
  return URL.createObjectURL(await response.blob());
}

/** An image to show in a message: its small picture, else the image itself. */
export const messageImageUrl = (fileId: string): Promise<string> => previewUrl(fileId).catch(() => fileObjectUrl(fileId));
