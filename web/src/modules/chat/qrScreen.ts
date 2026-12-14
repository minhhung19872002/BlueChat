import { useEffect, useState } from "react";

/**
 * QR code protection for images from people outside the organisation (T-496). Teams blurs such images until the reader
 * chooses to show them, and the blur says nothing about whether the code is harmful (Message Center MC1470410, read
 * 2026-12-14). BlueChat finds the code itself: the three finder patterns every QR code has in its corners, each a dark
 * square ring around a dark centre, which a line through its middle crosses as dark:light:dark:light:dark in 1:1:3:1:1.
 */

/** Largest side the image is scaled down to before looking (keeps a phone photo to a few hundred thousand pixels). */
const MAX_SIDE = 640;

interface Finder { x: number; y: number; module: number; hits: number }

/** Whether runs of 7 modules look like 1:1:3:1:1, each part within half a module. */
function finderRatio(counts: readonly number[]): boolean {
  const total = counts.reduce((sum, count) => sum + count, 0);
  if (total < 7) return false;
  const module = total / 7;
  const slack = module / 2;
  return Math.abs(module - counts[0]!) < slack && Math.abs(module - counts[1]!) < slack && Math.abs(3 * module - counts[2]!) < 3 * slack
    && Math.abs(module - counts[3]!) < slack && Math.abs(module - counts[4]!) < slack;
}

/** The pattern across column `x` around row `y`: its centre row, or null when the column does not cross a finder there. */
function crossCheckVertical(dark: Uint8Array, width: number, height: number, x: number, y: number, horizontal: number): number | null {
  const counts = [0, 0, 0, 0, 0];
  const at = (row: number) => dark[row * width + x] === 1;
  let row = y;
  // Up from the centre: dark centre, light ring, dark ring.
  while (row >= 0 && at(row)) { counts[2]!++; row--; }
  while (row >= 0 && !at(row)) { counts[1]!++; row--; }
  while (row >= 0 && at(row)) { counts[0]!++; row--; }
  row = y + 1;
  while (row < height && at(row)) { counts[2]!++; row++; }
  while (row < height && !at(row)) { counts[3]!++; row++; }
  while (row < height && at(row)) { counts[4]!++; row++; }
  const total = counts.reduce((sum, count) => sum + count, 0);
  // A square: as tall as it is wide, give or take.
  if (!finderRatio(counts) || Math.abs(total - horizontal) > horizontal * 0.4) return null;
  return row - counts[4]! - counts[3]! - counts[2]! / 2;
}

/**
 * Whether a picture (luminance 0–255, row by row) holds three QR finder patterns of one size at the corners of a right
 * angle. Pure and synchronous so it can be tested without a canvas.
 */
export function hasQrCode(luminance: ArrayLike<number>, width: number, height: number): boolean {
  if (width < 21 || height < 21) return false;
  let sum = 0;
  for (let i = 0; i < width * height; i++) sum += luminance[i]!;
  const threshold = sum / (width * height);
  const dark = new Uint8Array(width * height);
  for (let i = 0; i < width * height; i++) dark[i] = luminance[i]! < threshold ? 1 : 0;

  const finders: Finder[] = [];
  const add = (x: number, y: number, module: number) => {
    const near = finders.find((f) => Math.abs(f.x - x) <= f.module * 2 && Math.abs(f.y - y) <= f.module * 2
      && Math.abs(f.module - module) <= Math.max(f.module, module) * 0.5);
    if (near) {
      near.x = (near.x * near.hits + x) / (near.hits + 1);
      near.y = (near.y * near.hits + y) / (near.hits + 1);
      near.module = (near.module * near.hits + module) / (near.hits + 1);
      near.hits++;
    } else if (finders.length < 200) {
      finders.push({ x, y, module, hits: 1 });
    }
  };

  for (let y = 0; y < height; y++) {
    // The last five runs along the row (dark, light, dark, light, dark); `state` is the run being counted.
    let counts = [0, 0, 0, 0, 0];
    let state = 0;
    const test = (end: number) => {
      if (!finderRatio(counts)) return;
      const total = counts.reduce((s, c) => s + c, 0);
      const centreX = Math.floor(end - counts[4]! - counts[3]! - counts[2]! / 2);
      const centreY = crossCheckVertical(dark, width, height, centreX, y, total);
      if (centreY !== null) add(centreX, centreY, total / 7);
    };
    for (let x = 0; x < width; x++) {
      if (dark[y * width + x] === 1) {
        if (state % 2 === 1) state++; // light to dark
        counts[state]!++;
      } else if (state % 2 === 1) {
        counts[state]!++;
      } else if (state === 0 && counts[0] === 0) {
        // Light before the first dark run: nothing to count yet.
      } else if (state === 4) {
        // Five runs ended: test them, then keep the last three as the start of the next five.
        test(x);
        counts = [counts[2]!, counts[3]!, counts[4]!, 1, 0];
        state = 3;
      } else {
        state++;
        counts[state]!++;
      }
    }
    if (state === 4) test(width);
  }

  // A finder seen along at least two rows; then any three of one size making a right angle, far enough apart for a code.
  const seen = finders.filter((f) => f.hits >= 2);
  for (let a = 0; a < seen.length; a++) {
    for (let b = a + 1; b < seen.length; b++) {
      for (let c = b + 1; c < seen.length; c++) {
        const trio = [seen[a]!, seen[b]!, seen[c]!];
        const sizes = trio.map((f) => f.module);
        if (Math.max(...sizes) > Math.min(...sizes) * 1.5) continue;
        const module = sizes.reduce((s, m) => s + m, 0) / 3;
        const d = (p: Finder, q: Finder) => Math.hypot(p.x - q.x, p.y - q.y);
        const sides = [d(trio[0]!, trio[1]!), d(trio[0]!, trio[2]!), d(trio[1]!, trio[2]!)].sort((p, q) => p - q);
        const [short, middle, long] = sides as [number, number, number];
        // The smallest code (version 1) has its finder centres 14 modules apart.
        if (short < module * 12 || middle > short * 1.3) continue;
        if (Math.abs(long * long - (short * short + middle * middle)) <= long * long * 0.2) return true;
      }
    }
  }
  return false;
}

/** Looks at an image (an object URL) in the browser: drawn on a canvas, scaled down, then {@link hasQrCode}. */
export async function imageHasQrCode(url: string): Promise<boolean> {
  const image = new Image();
  image.src = url;
  try {
    await image.decode();
  } catch {
    return false;
  }
  const scale = Math.min(1, MAX_SIDE / Math.max(image.naturalWidth, image.naturalHeight));
  const width = Math.max(1, Math.round(image.naturalWidth * scale));
  const height = Math.max(1, Math.round(image.naturalHeight * scale));
  const canvas = document.createElement("canvas");
  canvas.width = width;
  canvas.height = height;
  const context = canvas.getContext("2d", { willReadFrequently: true });
  if (!context) return false;
  // Transparent parts count as white, as they show on a light page.
  context.fillStyle = "#fff";
  context.fillRect(0, 0, width, height);
  context.drawImage(image, 0, 0, width, height);
  const { data } = context.getImageData(0, 0, width, height);
  const luminance = new Uint8Array(width * height);
  for (let i = 0; i < width * height; i++) luminance[i] = (data[i * 4]! * 299 + data[i * 4 + 1]! * 587 + data[i * 4 + 2]! * 114) / 1000;
  return hasQrCode(luminance, width, height);
}

/** How images are looked at; tests (jsdom has no canvas) put their own answer here. */
export const qrScreening = { detect: imageHasQrCode };

/** Answers per file (a file's bytes never change) and the files the reader chose to show, for this page. */
const answers = new Map<string, Promise<boolean>>();
const shown = new Set<string>();

/**
 * Whether an image is hidden behind the QR notice: `screen` for images from guests and people of other organisations.
 * Hidden while it is being looked at too, so a code never shows for a moment before the blur.
 */
export function useQrScreen(fileId: string, url: string | null, screen: boolean) {
  const [found, setFound] = useState<boolean | null>(null);
  const [revealed, setRevealed] = useState(() => shown.has(fileId));
  useEffect(() => {
    setFound(null);
    setRevealed(shown.has(fileId));
    if (!screen || !url) return;
    let live = true;
    let answer = answers.get(fileId);
    if (!answer) {
      answer = qrScreening.detect(url).catch(() => false);
      answers.set(fileId, answer);
    }
    void answer.then((value) => { if (live) setFound(value); });
    return () => { live = false; };
  }, [fileId, url, screen]);
  return {
    /** Blurred: still looking, or a code was found and the reader has not chosen to show it. */
    hidden: screen && !revealed && found !== false,
    /** A code was found (the notice and "Show image" appear). */
    found: screen && found === true,
    reveal: () => { shown.add(fileId); setRevealed(true); },
  };
}
