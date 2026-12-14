import { describe, expect, it } from "vitest";
import { hasQrCode } from "./qrScreen";

/** A seeded generator, so the "random" modules are the same on every run. */
function seeded(seed: number) {
  let state = seed;
  return () => {
    state = (state * 1664525 + 1013904223) >>> 0;
    return state / 2 ** 32;
  };
}

/** A version 2 code's layout (25×25 modules): finder patterns in three corners, timing lines, random data elsewhere. */
function qrModules(seed: number, finders: [number, number][] = [[0, 0], [18, 0], [0, 18]]): boolean[][] {
  const size = 25;
  const random = seeded(seed);
  const grid = Array.from({ length: size }, () => Array.from({ length: size }, () => random() < 0.5));
  for (const [left, top] of finders) {
    // Separator (one light module round) then the 7×7 ring around a 3×3 centre.
    for (let y = -1; y <= 7; y++) {
      for (let x = -1; x <= 7; x++) {
        const gy = top + y;
        const gx = left + x;
        if (gy < 0 || gx < 0 || gy >= size || gx >= size) continue;
        const ring = x === 0 || x === 6 || y === 0 || y === 6;
        const centre = x >= 2 && x <= 4 && y >= 2 && y <= 4;
        grid[gy]![gx] = x >= 0 && x <= 6 && y >= 0 && y <= 6 && (ring || centre);
      }
    }
  }
  for (let i = 8; i < 17; i++) { grid[6]![i] = i % 2 === 0; grid[i]![6] = i % 2 === 0; }
  return grid;
}

/** Draws modules as dark (30) on light (235), with a quiet zone, `scale` pixels per module, at an offset in a larger picture. */
function picture(grid: boolean[][], scale: number, width: number, height: number, offset: [number, number] = [20, 20]) {
  const pixels = new Uint8Array(width * height).fill(235);
  grid.forEach((row, y) => row.forEach((on, x) => {
    if (!on) return;
    for (let dy = 0; dy < scale; dy++) {
      for (let dx = 0; dx < scale; dx++) pixels[(offset[1] + y * scale + dy) * width + offset[0] + x * scale + dx] = 30;
    }
  }));
  return pixels;
}

const rotate = (grid: boolean[][]) => grid[0]!.map((_, x) => grid.map((row) => row[x]!).reverse());

describe("QR code screening (T-496)", () => {
  it("finds a code by its three finder patterns, at several sizes, turned, and among other things in the picture", () => {
    for (const scale of [2, 3, 5, 9]) {
      const side = 25 * scale + 40;
      expect(hasQrCode(picture(qrModules(scale), scale, side, side), side, side), `scale ${scale}`).toBe(true);
    }
    const turned = rotate(qrModules(7));
    expect(hasQrCode(picture(turned, 4, 140, 140), 140, 140)).toBe(true);
    // A code in a corner of a wide screenshot with noise around it.
    const random = seeded(3);
    const shot = picture(qrModules(11), 4, 600, 300, [420, 150]);
    for (let y = 0; y < 300; y++) for (let x = 0; x < 380; x++) shot[y * 600 + x] = random() < 0.5 ? 60 : 210;
    expect(hasQrCode(shot, 600, 300)).toBe(true);
  });

  it("does not take noise, stripes, a chequerboard, a gradient or a single finder-like square for a code", () => {
    const random = seeded(5);
    const noise = Uint8Array.from({ length: 300 * 300 }, () => (random() < 0.5 ? 20 : 240));
    expect(hasQrCode(noise, 300, 300)).toBe(false);
    const stripes = Uint8Array.from({ length: 200 * 200 }, (_, i) => ((i % 200) % 8 < 4 ? 20 : 240));
    expect(hasQrCode(stripes, 200, 200)).toBe(false);
    const chequer = Uint8Array.from({ length: 200 * 200 }, (_, i) => ((Math.floor((i % 200) / 5) + Math.floor(i / 1000)) % 2 ? 20 : 240));
    expect(hasQrCode(chequer, 200, 200)).toBe(false);
    const gradient = Uint8Array.from({ length: 256 * 100 }, (_, i) => i % 256);
    expect(hasQrCode(gradient, 256, 100)).toBe(false);
    // One finder (a logo-like square) and two missing: not a code.
    expect(hasQrCode(picture(qrModules(9, [[0, 0]]), 4, 140, 140), 140, 140)).toBe(false);
    expect(hasQrCode(new Uint8Array(10 * 10), 10, 10)).toBe(false);
  });
});
