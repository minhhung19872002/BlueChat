/**
 * The picture work of brightening and softening my camera (T-989, docs/00 D151), on the camera's own planes: a full-size plane of light
 * (Y) and two of colour at half the size (I420), or one with both interleaved (NV12). Not through RGB or the graphics card, so the
 * colours others get are the camera's, and it keeps up on a computer without one.
 */

/** The points of the picture at which the light is measured. */
export const PROBE = { width: 32, height: 18 } as const;
/** A picture this light on average (0–1) is left alone. */
export const WELL_LIT = 0.42;
/** The strongest lift: a black picture (the lens covered) must not turn into bright noise. */
const STRONGEST = 0.5;

/** One plane of a picture: where it starts in the buffer and how far apart its rows are. */
export interface Plane { offset: number; stride: number }
export interface Picture {
  data: Uint8Array;
  width: number;
  height: number;
  /** Y, then U and V, or one plane of both. */
  planes: Plane[];
  /** Light goes from 0 to 255 instead of the usual 16 to 235. */
  fullRange: boolean;
}

const rangeOf = (picture: Picture) => picture.fullRange ? { black: 0, span: 255 } : { black: 16, span: 219 };

/** How light a picture is, 0–1; the middle, where the person is, counts up to three times as much as the edges. */
export function lightOf(picture: Picture): number {
  const { data, width, height, planes: [light] } = picture;
  const { black, span } = rangeOf(picture);
  let sum = 0;
  let weights = 0;
  for (let y = 0; y < PROBE.height; y++) {
    for (let x = 0; x < PROBE.width; x++) {
      const across = (x + 0.5) / PROBE.width;
      const down = (y + 0.5) / PROBE.height;
      const weight = 1 + 2 * Math.max(0, 1 - 2 * Math.hypot(across - 0.5, down - 0.5));
      sum += weight * (data[light!.offset + Math.floor(down * height) * light!.stride + Math.floor(across * width)]! - black) / span;
      weights += weight;
    }
  }
  return Math.min(1, Math.max(0, sum / weights));
}

/** The exponent that lifts a picture this light towards WELL_LIT: 1 leaves it as it is, smaller lifts dark parts more than light ones. */
export function liftFor(light: number): number {
  if (light >= WELL_LIT) return 1;
  return Math.max(STRONGEST, Math.log(WELL_LIT) / Math.log(Math.max(light, 0.001)));
}

/** Brightens in place. The colour grows with the light, or a lifted picture would look grey; less so where it is nearly all noise. */
export function brighten(picture: Picture, lift: number): void {
  const { data, width, height, planes } = picture;
  const { black, span } = rangeOf(picture);
  const lights = new Uint8ClampedArray(256);
  const colours = new Float32Array(256);
  for (let value = 0; value < 256; value++) {
    const own = Math.max(0, (value - black) / span);
    const gain = ((own + 0.05) / 1.05) ** (lift - 1);
    lights[value] = Math.min(black + span, black + own * gain * span);
    colours[value] = Math.min(2.5, Math.max(1, gain));
  }
  const [light, ...rest] = planes as [Plane, ...Plane[]];
  const step = rest.length === 1 ? 2 : 1;
  for (let y = 0; y < height; y += 2) {
    const row = light.offset + y * light.stride;
    for (let x = 0, c = 0; x < width; x += 2, c += step) {
      const gain = colours[data[row + x]!]!;
      if (gain === 1) continue;
      for (const plane of rest) {
        const at = plane.offset + (y >> 1) * plane.stride + c;
        for (let part = at; part < at + step; part++) data[part] = Math.min(240, Math.max(16, 128.5 + (data[part]! - 128) * gain));
      }
    }
  }
  for (let y = 0; y < height; y++) {
    const row = light.offset + y * light.stride;
    for (let x = row; x < row + width; x++) data[x] = lights[data[x]!]!;
  }
}

/** The mean of the square around each value, by running sums: the same work whatever the reach. */
function boxMean(from: Float32Array, to: Float32Array, rows: Float32Array, columns: Float32Array, width: number, height: number, reach: number): void {
  const size = 2 * reach + 1;
  const right = width - 1;
  for (let y = 0; y < height; y++) {
    const row = y * width;
    let sum = from[row]! * (reach + 1);
    for (let x = 1; x <= reach; x++) sum += from[row + Math.min(x, right)]!;
    for (let x = 0; x < width; x++) {
      rows[row + x] = sum;
      sum += from[row + (x + reach + 1 < right ? x + reach + 1 : right)]! - from[row + (x > reach ? x - reach : 0)]!;
    }
  }
  const bottom = height - 1;
  for (let x = 0; x < width; x++) columns[x] = rows[x]! * (reach + 1);
  for (let y = 1; y <= reach; y++) for (let x = 0, row = Math.min(y, bottom) * width; x < width; x++) columns[x]! += rows[row + x]!;
  const share = 1 / (size * size);
  for (let y = 0; y < height; y++) {
    const row = y * width;
    const enters = Math.min(y + reach + 1, bottom) * width;
    const leaves = Math.max(y - reach, 0) * width;
    for (let x = 0; x < width; x++) {
      to[row + x] = columns[x]! * share;
      columns[x]! += rows[enters + x]! - rows[leaves + x]!;
    }
  }
}

/**
 * Differences about this large in the light (squared, of 255) are half evened out: skin is well under it, eyes, hair and outlines over.
 * Where the picture is darker everything differs less, so less is evened out: outlines stay in a dark room, and dark skin is treated as
 * light skin is.
 */
const EVEN = 110;
const EVEN_LEAST = 12;
const EVEN_FROM = 90;

/**
 * Softens in place, keeping edges: a guided filter with the picture as its own guide (He and others, "Guided Image Filtering", 2010),
 * its coefficients worked out at half the size ("Fast Guided Filter", 2015). Only the light: skin's grain is there, and colours stay.
 */
export class Softener {
  private width = 0;
  private height = 0;
  private work: Float32Array[] = [];

  soften(picture: Picture): void {
    const { data, width, height, planes: [light] } = picture;
    const [w, h] = [width >> 1, height >> 1];
    if (w < 1 || h < 1) return;
    if (this.width !== w || this.height !== h) {
      [this.width, this.height] = [w, h];
      this.work = Array.from({ length: 6 }, () => new Float32Array(w * h));
      this.work.push(new Float32Array(w), new Float32Array(w + 1), new Float32Array(w + 1));
    }
    const [small, squares, slope, base, rows, spare, columns, slopes, bases] = this.work as [Float32Array, Float32Array, Float32Array, Float32Array, Float32Array, Float32Array,
      Float32Array, Float32Array, Float32Array];
    const { offset, stride } = light!;
    const { black } = rangeOf(picture);
    const reach = Math.max(1, Math.round(Math.min(width, height) / 240));
    for (let y = 0, to = 0; y < h; y++) {
      const row = offset + 2 * y * stride;
      for (let x = row; x < row + 2 * w; x += 2, to++) {
        const mean = (data[x]! + data[x + 1]! + data[x + stride]! + data[x + stride + 1]!) / 4;
        small[to] = mean;
        squares[to] = mean * mean;
      }
    }
    boxMean(small, base, rows, columns, w, h, reach);
    boxMean(squares, slope, rows, columns, w, h, reach);
    for (let i = 0; i < w * h; i++) {
      const mean = base[i]!;
      const varies = Math.max(0, slope[i]! - mean * mean);
      const shade = Math.min(1, Math.max(0, mean - black) / EVEN_FROM);
      const keep = varies / (varies + Math.max(EVEN_LEAST, EVEN * shade * shade));
      small[i] = keep;
      squares[i] = mean * (1 - keep);
    }
    boxMean(small, slope, rows, columns, w, h, reach);
    boxMean(squares, spare, rows, columns, w, h, reach);
    for (let y = 0; y < height; y++) {
      // Between the rows and columns worked out, so no steps show.
      const at = Math.min(h - 1, y >> 1);
      const next = Math.min(h - 1, Math.max(0, at + (y & 1 ? 1 : -1)));
      for (let x = 0; x < w; x++) {
        slopes[x] = slope[at * w + x]! * 0.75 + slope[next * w + x]! * 0.25;
        bases[x] = spare[at * w + x]! * 0.75 + spare[next * w + x]! * 0.25;
      }
      slopes[w] = slopes[w - 1]!;
      bases[w] = bases[w - 1]!;
      const row = offset + y * stride;
      for (let x = 0; x < width; x++) {
        const near = Math.min(w - 1, x >> 1);
        const beside = x & 1 ? near + 1 : near > 0 ? near - 1 : 0;
        data[row + x] = data[row + x]! * (slopes[near]! * 0.75 + slopes[beside]! * 0.25) + bases[near]! * 0.75 + bases[beside]! * 0.25 + 0.5;
      }
    }
  }
}
