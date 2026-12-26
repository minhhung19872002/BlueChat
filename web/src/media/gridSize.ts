// How many people a page of the grid shows (T-978) and the video slots it needs. Pure: the call view and the tests share it.

import { PAGE_SIZES, VIDEO_TILES, slotsFor, type PageSize } from "./callConnection";

/**
 * "Select max gallery size" (Microsoft Support "Customize your meeting view in Microsoft Teams", read 2026-12-26): "choose how many people
 * you want to see"; the sizes are those of "Use video in Microsoft Teams" (same day): "you can choose to view 4, 9, 16, or 49 people at a
 * time, depending on how many people are in your meeting." Auto is BlueChat's default: as many as the window and the device carry.
 */
export type MaxGridSize = "auto" | PageSize;

export function readMaxGridSize(value: string | null): MaxGridSize {
  return PAGE_SIZES.find((size) => String(size) === value) ?? "auto";
}

export interface GridSpace { width: number; height: number }

/** The room a page needs: [size, width, height] in CSS pixels; by itself (comfortable tiles), and at least when the person asked for it. */
const COMFORTABLE: readonly (readonly [PageSize, number, number])[] = [[49, 1540, 800], [16, 960, 480], [9, 640, 400]];
const SMALLEST: readonly (readonly [PageSize, number, number])[] = [[49, 900, 500], [16, 640, 360], [9, 480, 300]];

const largest = (table: typeof COMFORTABLE, space: GridSpace, allowed: (size: PageSize) => boolean): PageSize =>
  table.find(([size, width, height]) => space.width >= width && space.height >= height && allowed(size))?.[0] ?? 4;

export interface GridInput {
  max: MaxGridSize;
  space: GridSpace;
  /** The others in the grid. */
  people: number;
  /** The large gallery may be used: enough cameras are on (T-730). */
  large: boolean;
  /** The grid stands alone: no shared screen above it, not the speaker or content layout, not the small window. */
  alone: boolean;
  /** The device should be spared (efficiency mode, few cores). */
  modest: boolean;
}

/** People on a page. A choice is a maximum: a phone's window still shows four. By itself no page is larger than the people there are. */
export function pageSizeFor({ max, space, people, large, alone, modest }: GridInput): PageSize {
  if (max !== "auto") return largest(SMALLEST, space, (size) => size <= max && (size !== 49 || large));
  if (!alone || modest) return 4;
  const fits = largest(COMFORTABLE, space, (size) => size !== 49 || large);
  return PAGE_SIZES.find((size) => size >= Math.min(people, fits)) ?? fits;
}

/**
 * The slots to open. A size the person chose opens its slots at once; by itself only the cameras that are on count, in steps of the page
 * sizes, so that people without a camera cost nothing and not every camera means a new offer.
 */
export function slotsNeeded(max: MaxGridSize, pageSize: PageSize, cameras: number): number {
  if (max !== "auto") return slotsFor(pageSize);
  return cameras <= VIDEO_TILES ? VIDEO_TILES : slotsFor(PAGE_SIZES.find((size) => size >= Math.min(cameras, pageSize)) ?? pageSize);
}

/** Columns of a page with more than four people; the stylesheet does the smaller ones. */
export function gridColumns(tiles: number): number {
  return tiles <= 4 ? 2 : Math.max(3, Math.ceil(Math.sqrt(tiles)));
}

/** From this width on, a tile of a big page shows more than the quarter layer (320 pixels wide for a 720p camera) can give. */
export const HALF_LAYER_WIDTH = 480;
