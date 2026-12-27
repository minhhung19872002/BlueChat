// Meeting layouts (spec 9.3, T-159–T-163): which people get the video slots, which one is large, and on which page.
// Pure, so the call view and its tests share it; the connection then asks the node for exactly these tiles.

import { layerFor } from "./callConnection";
import { HALF_LAYER_WIDTH, gridColumns } from "./gridSize";

/** At most this many people in the spotlight at once, as the node keeps it (T-1024). */
export const MAX_SPOTLIGHTS = 7;

/** Grid: everyone in equal tiles, page by page. Speaker: one large tile and a strip. Content: the shared screen and a strip. */
export type Layout = "grid" | "speaker" | "content";

export interface ArrangeInput {
  /** Others in the call, in roster order (node ids). */
  participants: string[];
  /** Others sharing a screen now, first come first; two are shown (T-959). */
  sharing: string[];
  speaker: string | null;
  /** In the spotlight for everyone (an organiser or presenter chose, T-162, T-1024), first come first. */
  spotlights: string[];
  /** Pinned for me only (T-161). */
  pinned: string | null;
  /** Hide people whose camera is off (T-163); the spotlight and my pin stay. */
  hideCameraOff: boolean;
  cameraOff: ReadonlySet<string>;
  layout: Layout;
  page: number;
  /** Video slots on my connection (one per tile, the shared screen takes one). */
  slots: number;
  /** People with their camera on come before the others (T-376), after the spotlight and my pin; order kept otherwise. */
  videoFirst?: boolean;
  /** At most this many people on a page (T-375); the slots when not said. */
  perPage?: number;
  /** The grid's width in CSS pixels when known: wide tiles of a big page get the half layer (T-978). */
  width?: number;
  /** The person sharing shows their video beside the content (T-503): kept on the stage at the full layer, even with "Content only". */
  beside?: boolean;
  /** A town hall's audience with "Content only" (T-502): the shared screen and nobody else. */
  contentOnly?: boolean;
  /** My preferred signers on screen (T-498, sign language mode): after the spotlight and my pin, always on the stage, at the full layer. */
  signers?: string[];
}

export interface Arrangement {
  screen: string | null;
  /** The screens shown (T-959): `screen` and, while two people share, the other one beside it. */
  screens: string[];
  /** Whose video shows beside the shared screen (T-503); their tile stays watched but is drawn inside the screen. */
  beside: string | null;
  /** People on screen now, in order; the large one first when there is one. */
  tiles: string[];
  big: string | null;
  /** The large tiles: `big`, or everyone in the spotlight when they are several (T-1024). */
  bigs: string[];
  page: number;
  pages: number;
  /** The simulcast layer each watched stream needs: the screen first (when shown), then the tiles. */
  layers: number[];
}

export function arrange(input: ArrangeInput): Arrangement {
  const screens = input.sharing.slice(0, 2);
  const screen = screens[0] ?? null;
  const shared = screens.map(() => 2);
  // Two screens take the whole width: the presenter's video goes back among the tiles.
  const beside = screens.length === 1 && input.beside ? screen : null;
  // The video beside the content needs the full layer and a place on every page, as a signer does.
  const signers = beside && !(input.signers ?? []).includes(beside) ? [...(input.signers ?? []), beside] : input.signers ?? [];
  const kept = input.participants.filter((id) => !input.hideCameraOff || !input.cameraOff.has(id) || input.spotlights.includes(id) || id === input.pinned
    || signers.includes(id));
  // The spotlight first, then my pin, then my signers, then everyone else as they came.
  const first = [...input.spotlights, input.pinned, ...signers].filter((id, i, all): id is string => !!id && kept.includes(id) && all.indexOf(id) === i);
  const rest = kept.filter((id) => !first.includes(id));
  const ordered = [...first, ...(input.videoFirst ? [...rest.filter((id) => !input.cameraOff.has(id)), ...rest.filter((id) => input.cameraOff.has(id))] : rest)];
  const room = Math.max(1, Math.min(input.perPage ?? input.slots, input.slots - screens.length));

  if (input.layout === "speaker" && ordered.length > 0) {
    const big = first[0] ?? (input.speaker && ordered.includes(input.speaker) ? input.speaker : ordered[0]!);
    const tiles = [big, ...ordered.filter((id) => id !== big)].slice(0, room);
    const lit = tiles.filter((id) => input.spotlights.includes(id));
    const bigs = lit.length > 1 ? lit : [big];
    // Three or more share the large area: half the width each at most, so the half layer does.
    const large = bigs.length > 2 ? 1 : 2;
    return { screen, screens, beside, tiles, big, bigs, page: 0, pages: 1,
      layers: [...shared, ...tiles.map((id) => (signers.includes(id) ? 2 : bigs.includes(id) ? large : 0))] };
  }

  if (input.layout === "content" && screen) {
    const tiles = input.contentOnly ? (beside && ordered.includes(beside) ? [beside] : []) : ordered.slice(0, Math.min(room, Math.max(3, first.length)));
    return { screen, screens, beside, tiles, big: null, bigs: [], page: 0, pages: 1, layers: [...shared, ...tiles.map((id) => (signers.includes(id) ? 2 : 0))] };
  }

  // My signers stay on every page ("Signers stay on center stage while their video is on"); the others page through the rest of the room.
  // (with the spotlight and my pin before them, in that order).
  const fixed = first.some((id) => signers.includes(id)) ? first.slice(0, Math.max(0, room - 1)) : [];
  const others = ordered.filter((id) => !fixed.includes(id));
  const roomLeft = Math.max(1, room - fixed.length);
  const pages = Math.max(1, Math.ceil(others.length / roomLeft));
  const page = Math.min(Math.max(0, input.page), pages - 1);
  const tiles = [...fixed, ...others.slice(page * roomLeft, page * roomLeft + roomLeft)];
  // A big page on a big window has tiles the quarter layer is too coarse for (T-978); up to four tiles keep their layers.
  const wide = tiles.length > 4 && screens.length === 0 && (input.width ?? 0) / gridColumns(tiles.length) >= HALF_LAYER_WIDTH;
  const layer = wide ? 1 : layerFor(tiles.length + 4 * screens.length);
  return { screen, screens, beside, tiles, big: null, bigs: [], page, pages, layers: [...shared, ...tiles.map((id) => (signers.includes(id) ? 2 : layer))] };
}

/** How several large tiles share the large area (T-1024): how many beside each other and in how many rows, on a wide and on an upright screen. */
export function largeTiles(count: number): { across: number; rows: number; acrossTall: number; rowsTall: number } {
  const across = count <= 3 ? Math.max(1, count) : count === 4 ? 2 : count <= 6 ? 3 : 4;
  const acrossTall = count <= 3 ? 1 : 2;
  return { across, rows: Math.max(1, Math.ceil(count / across)), acrossTall, rowsTall: Math.max(1, Math.ceil(count / acrossTall)) };
}
