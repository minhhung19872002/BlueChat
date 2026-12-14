import { useEffect, useRef } from "react";

/**
 * Spatial audio (T-587; Microsoft Support "Spatial audio in Microsoft Teams meetings", read 2026-12-15: "you'll hear other participants'
 * voices coming from their relative positions on the meeting screen"; it needs "more than two participants in gallery view", and
 * "One-on-one calls and large meetings with more than 100 attendees are not yet supported"; with music mode "you won't receive
 * high-fidelity audio"). Each voice goes left or right as far as its tile sits across the gallery; BlueChat leaves it off in music mode.
 */
export const SPATIAL_MAX_PEOPLE = 100;

/** How far left (-) or right (+) a tile sits across the gallery, kept short of the very edge so no voice is in one ear only. */
export function panFor(tile: { left: number; width: number }, area: { left: number; width: number }): number {
  if (area.width <= 0) return 0;
  const centre = (tile.left + tile.width / 2 - area.left) / area.width;
  return Math.max(-1, Math.min(1, centre * 2 - 1)) * 0.8;
}

/** Whether spatial audio applies now: turned on, more than two in the call and at most 100, the gallery, not music mode. */
export function spatialApplies(on: boolean, people: number, gallery: boolean, musicMode: boolean): boolean {
  return on && people > 2 && people <= SPATIAL_MAX_PEOPLE && gallery && !musicMode;
}

/**
 * Plays the call's voices through Web Audio, each panned to where its speaker's tile is (`[data-participant]` inside `area`).
 * The page's own audio elements stay, muted, as Chromium only feeds a remote WebRTC track into Web Audio while an element plays it.
 */
export function useSpatialAudio(active: boolean, tracks: MediaStreamTrack[], owners: Map<string, string> | undefined, speaker: string,
  area: React.RefObject<HTMLElement | null>): void {
  const ownersRef = useRef(owners);
  ownersRef.current = owners;
  useEffect(() => {
    const AudioContextClass = window.AudioContext as typeof AudioContext | undefined;
    if (!active || !AudioContextClass || tracks.length === 0) return;
    const context = new AudioContextClass();
    const sink = context as AudioContext & { setSinkId?: (id: string) => Promise<void> };
    if (speaker && sink.setSinkId) void sink.setSinkId(speaker).catch(() => undefined);
    const voices = tracks.map((track) => {
      const source = context.createMediaStreamSource(new MediaStream([track]));
      const panner = context.createStereoPanner();
      source.connect(panner).connect(context.destination);
      return { track, source, panner };
    });
    const place = () => {
      const box = area.current?.getBoundingClientRect();
      for (const voice of voices) {
        const owner = ownersRef.current?.get(voice.track.id);
        const tile = owner ? area.current?.querySelector<HTMLElement>(`[data-participant="${CSS.escape(owner)}"]`) : null;
        const pan = box && tile ? panFor(tile.getBoundingClientRect(), box) : 0;
        voice.panner.pan.setTargetAtTime(pan, context.currentTime, 0.1);
      }
    };
    place();
    const timer = window.setInterval(place, 500);
    void context.resume().catch(() => undefined);
    return () => {
      window.clearInterval(timer);
      for (const voice of voices) { voice.source.disconnect(); voice.panner.disconnect(); }
      void context.close().catch(() => undefined);
    };
  }, [active, tracks, speaker, area]);
}
