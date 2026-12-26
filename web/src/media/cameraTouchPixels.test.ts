import { describe, expect, it } from "vitest";
import { Softener, WELL_LIT, brighten, liftFor, lightOf, type Picture } from "./cameraTouchPixels";

/** A picture whose light is `shade` (0–1) at each point, with one colour, laid out as cameras do (rows longer than the picture too). */
function picture(shade: (x: number, y: number) => number, { width = 320, height = 180, u = 118, v = 140, interleaved = false, fullRange = false } = {}): Picture {
  const stride = width + 16;
  const half = (width >> 1) + 8;
  const data = new Uint8Array(stride * height + 2 * half * (height >> 1));
  for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) data[y * stride + x] = Math.round(fullRange ? shade(x, y) * 255 : 16 + shade(x, y) * 219);
  const start = stride * height;
  const planes = interleaved ? [{ offset: 0, stride }, { offset: start, stride: 2 * half }]
    : [{ offset: 0, stride }, { offset: start, stride: half }, { offset: start + half * (height >> 1), stride: half }];
  for (let i = start; i < data.length; i++) data[i] = interleaved ? ((i - start) % 2 ? v : u) : i < start + half * (height >> 1) ? u : v;
  return { data, width, height, planes, fullRange };
}
const at = (p: Picture, x: number, y: number) => p.data[y * p.planes[0]!.stride + x]!;
const colour = (p: Picture) => p.planes.length === 2 ? [p.data[p.planes[1]!.offset], p.data[p.planes[1]!.offset + 1]] : [p.data[p.planes[1]!.offset], p.data[p.planes[2]!.offset]];
const grain = (p: Picture, left: number, right: number) => {
  let sum = 0;
  for (let y = 60; y < 120; y++) for (let x = left; x < right; x++) sum += Math.abs(at(p, x + 1, y) - at(p, x, y));
  return sum / 60 / (right - left);
};

describe("brightening (T-989)", () => {
  it("measures the light in either range, the middle counting more than the edges", () => {
    expect(lightOf(picture(() => 1))).toBeCloseTo(1);
    expect(lightOf(picture(() => 0))).toBe(0);
    expect(lightOf(picture(() => 0.5, { fullRange: true }))).toBeCloseTo(0.5, 1);
    const middle = (x: number, y: number) => Math.abs(x - 160) < 80 && Math.abs(y - 90) < 45;
    expect(lightOf(picture((x, y) => middle(x, y) ? 0.8 : 0.2))).toBeGreaterThan(0.25 * 0.8 + 0.75 * 0.2 + 0.03);
  });

  it("leaves a well lit picture alone, lifts a dark one towards it, and stops before noise", () => {
    expect(liftFor(WELL_LIT)).toBe(1);
    expect(liftFor(0.8)).toBe(1);
    expect(0.3 ** liftFor(0.3)).toBeCloseTo(WELL_LIT);
    expect(liftFor(0.41)).toBeGreaterThan(0.95);
    expect(liftFor(0)).toBe(0.5);
  });

  it.each([false, true])("lifts the dark, keeps black, white and hue, and never darkens (interleaved %s)", (interleaved) => {
    const dark = picture((x) => x < 100 ? 0 : x < 200 ? 0.12 : 1, { interleaved });
    const before = lightOf(dark);
    brighten(dark, liftFor(0.12));
    expect(at(dark, 10, 10)).toBe(16);
    expect((at(dark, 150, 10) - 16) / 219).toBeGreaterThan(0.24);
    expect(at(dark, 300, 10)).toBeGreaterThanOrEqual(233);
    expect(lightOf(dark)).toBeGreaterThan(before);
    const [u, v] = colour(dark);
    expect((u! - 128) / (v! - 128)).toBeCloseTo((118 - 128) / (140 - 128), 1);
    expect(v).toBeGreaterThan(140);
    const as = picture((x) => x / 320, { interleaved });
    const own = as.data.slice();
    brighten(as, 1);
    expect([...as.data].every((value, i) => Math.abs(value - own[i]!) <= 1)).toBe(true);
  });
});

describe("softening (T-989)", () => {
  it("evens out skin's grain, keeps a sharp edge and the average light, and leaves colours", () => {
    const face = picture((x, y) => x >= 240 ? 0.8 : 0.5 + ((x >> 1) + (y >> 1)) % 2 * 0.04);
    const [own, light] = [grain(face, 40, 200), lightOf(face)];
    const colours = face.data.slice(face.planes[1]!.offset);
    new Softener().soften(face);
    expect(grain(face, 40, 200)).toBeLessThan(own * 0.35);
    expect(at(face, 241, 90) - at(face, 238, 90)).toBeGreaterThan(0.85 * 0.28 * 219);
    expect(Math.abs(lightOf(face) - light)).toBeLessThan(0.01);
    expect(face.data.slice(face.planes[1]!.offset)).toEqual(colours);
  });

  it("keeps an outline in a dark room", () => {
    const dark = picture((x) => x >= 240 ? 0.12 : 0.04);
    new Softener().soften(dark);
    expect(at(dark, 241, 90) - at(dark, 238, 90)).toBeGreaterThan(0.8 * 0.08 * 219);
  });

  it("follows a change of size, odd ones too, and leaves a plain picture as it is", () => {
    const softener = new Softener();
    for (const [width, height] of [[320, 180], [161, 91], [2, 2], [640, 360]] as const) {
      const plain = picture(() => 0.4, { width, height });
      const value = at(plain, 0, 0);
      softener.soften(plain);
      for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) if (at(plain, x, y) !== value) throw new Error(`${width}x${height}: ${at(plain, x, y)} at ${x},${y}`);
    }
  });
});
