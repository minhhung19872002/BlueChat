// Meeting layouts (spec 9.3, T-159–T-163): which people get the video slots, which one is large, and on which page.
// Pure, so the call view and its tests share it; the connection then asks the node for exactly these tiles.

import { layerFor } from "./callConnection";

/** Grid: everyone in equal tiles, page by page. Speaker: one large tile and a strip. Content: the shared screen and a strip. */
export type Layout = "grid" | "speaker" | "content";

export interface ArrangeInput {
  /** Others in the call, in roster order (node ids). */
  participants: string[];
  /** Others sharing a screen now; the first one is shown. */
  sharing: string[];
  speaker: string | null;
  /** In the spotlight for everyone (the organiser chose, T-162). */
  spotlight: string | null;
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
}

export interface Arrangement {
  screen: string | null;
  /** People on screen now, in order; the large one first when there is one. */
  tiles: string[];
  big: string | null;
  page: number;
  pages: number;
  /** The simulcast layer each watched stream needs: the screen first (when shown), then the tiles. */
  layers: number[];
}

export function arrange(input: ArrangeInput): Arrangement {
  const screen = input.sharing[0] ?? null;
  const kept = input.participants.filter((id) => !input.hideCameraOff || !input.cameraOff.has(id) || id === input.spotlight || id === input.pinned);
  // The spotlight first, then my pin, then everyone else as they came.
  const first = [input.spotlight, input.pinned].filter((id, i, all): id is string => !!id && kept.includes(id) && all.indexOf(id) === i);
  const rest = kept.filter((id) => !first.includes(id));
  const ordered = [...first, ...(input.videoFirst ? [...rest.filter((id) => !input.cameraOff.has(id)), ...rest.filter((id) => input.cameraOff.has(id))] : rest)];
  const room = Math.max(1, Math.min(input.perPage ?? input.slots, input.slots - (screen ? 1 : 0)));

  if (input.layout === "speaker" && ordered.length > 0) {
    const big = first[0] ?? (input.speaker && ordered.includes(input.speaker) ? input.speaker : ordered[0]!);
    const tiles = [big, ...ordered.filter((id) => id !== big)].slice(0, room);
    return { screen, tiles, big, page: 0, pages: 1, layers: [...(screen ? [2] : []), ...tiles.map((id) => (id === big ? 2 : 0))] };
  }

  if (input.layout === "content" && screen) {
    const tiles = ordered.slice(0, Math.min(room, 3));
    return { screen, tiles, big: null, page: 0, pages: 1, layers: [2, ...tiles.map(() => 0)] };
  }

  const pages = Math.max(1, Math.ceil(ordered.length / room));
  const page = Math.min(Math.max(0, input.page), pages - 1);
  const tiles = ordered.slice(page * room, page * room + room);
  const layer = layerFor(tiles.length + (screen ? 4 : 0));
  return { screen, tiles, big: null, page, pages, layers: [...(screen ? [2] : []), ...tiles.map(() => layer)] };
}
