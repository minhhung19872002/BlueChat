import { CaretRightOutlined, PauseOutlined } from "@ant-design/icons";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { rewindApi, type RewindManifest, type RewindPart } from "../api/rewind";
import { callDuration } from "./duration";

/** How often the page asks for the parts stored since; a part is 20 s long. */
export const REWIND_POLL_MS = 15_000;

/** The part playing at a time of the event, or the next one when that time was not kept; null: past everything kept. */
export function partAt(parts: readonly RewindPart[], ms: number): RewindPart | null {
  return parts.find((p) => ms < p.startMs + p.durationMs) ?? null;
}

/** Where everything kept so far ends. */
export const keptUntil = (parts: readonly RewindPart[]) => Math.max(0, ...parts.map((p) => p.startMs + p.durationMs));

/** Who an event of the part named last up to a time: whose cameras show (stage), whose screens (screens). */
export function namedAt(events: RewindManifest["events"], type: "stage" | "screens", ms: number): string[] {
  let who: string[] = [];
  for (const e of events ?? []) if (e.type === type && e.atMs <= ms) who = e.participants ?? [];
  return who;
}

/** What of the live event can be rewound to, for its audience; null: nothing is kept (or I am not one of them). */
export function useRewind(callId: string, guestCode: string | null, enabled: boolean): RewindPart[] | null {
  const [parts, setParts] = useState<RewindPart[] | null>(null);
  useEffect(() => {
    if (!enabled) { setParts(null); return; }
    let live = true;
    const load = () => void rewindApi.index(callId, guestCode).then((r) => { if (live) setParts(r.available && r.parts.length > 0 ? r.parts : null); }).catch(() => undefined);
    load();
    const timer = window.setInterval(load, REWIND_POLL_MS);
    return () => { live = false; window.clearInterval(timer); };
  }, [callId, guestCode, enabled]);
  return parts;
}

/**
 * The progress bar of a live town hall (T-1020; Microsoft Support "Attend a town hall in Microsoft Teams", read 2026-12-27: "Rewind to previous moments
 * during a town hall or watch from the beginning if you join after it starts."): at its right end it is live; anywhere else starts the player there.
 */
export function RewindBar({ parts, at, playing, onSeek, onPlaying, onLive }: {
  parts: RewindPart[]; at: number | null; playing: boolean; onSeek: (ms: number) => void; onPlaying: (playing: boolean) => void; onLive: () => void;
}) {
  const { t } = useTranslation();
  const end = keptUntil(parts);
  const value = at === null ? end : Math.min(at, end);
  const behind = callDuration(Math.round((end - value) / 1000));
  return <div className="bc-call-rewind" role="group" aria-label={t("townHall.rewind")}>
    {at === null
      ? <button type="button" onClick={() => onSeek(0)}>{t("townHall.fromStart")}</button>
      : <button type="button" className="bc-call-rewind-play" aria-label={t(playing ? "recording.pause" : "recording.play")} onClick={() => onPlaying(!playing)}>
        {playing ? <PauseOutlined aria-hidden="true" /> : <CaretRightOutlined aria-hidden="true" />}</button>}
    <span>{callDuration(Math.floor(value / 1000))}</span>
    <input type="range" min={0} max={Math.max(1, end)} step={1000} value={value} aria-label={t("townHall.rewindPosition")}
      aria-valuetext={at === null ? t("townHall.liveNow") : t("townHall.behind", { time: behind })}
      onChange={(e) => { const ms = Number(e.target.value); if (ms >= end - 1000) onLive(); else onSeek(ms); }} />
    {at === null ? <span className="bc-call-rewind-live">{t("townHall.liveNow")}</span>
      : <button type="button" className="bc-primary" onClick={onLive}>{t("townHall.watchLive")}</button>}
  </div>;
}

interface LoadedPart { manifest: RewindManifest; urls: Map<string, string> }

/** The kept event playing from a moment, one part after another; the next part is fetched while one plays. */
export function RewindPlayer({ callId, guestCode, parts, at, playing, speaker = "", muted = false, nameOf, onTime, onEnd }: {
  callId: string; guestCode: string | null; parts: RewindPart[]; at: number; playing: boolean; speaker?: string; muted?: boolean;
  nameOf: (participant: string) => string; onTime: (ms: number) => void; onEnd: () => void;
}) {
  const { t } = useTranslation();
  const part = partAt(parts, at);
  const number = part?.number ?? null;
  const next = part ? parts.find((p) => p.startMs >= part.startMs + part.durationMs)?.number ?? null : null;
  const cache = useRef(new Map<number, Promise<LoadedPart | null>>());
  const [loaded, setLoaded] = useState<{ number: number; part: LoadedPart | null } | null>(null);
  const elements = useRef(new Map<string, HTMLMediaElement>());
  // The last picture of each person when a part ends: shown until the next part's first one.
  const last = useRef(new Map<string, string>());

  useEffect(() => {
    if (number === null) { onEnd(); return; }
    let live = true;
    const load = (n: number) => {
      const known = cache.current.get(n);
      if (known) return known;
      const loading = rewindApi.part(callId, guestCode, n).catch(() => null);
      cache.current.set(n, loading);
      return loading;
    };
    void load(number).then((p) => { if (live) setLoaded({ number, part: p }); });
    if (next !== null) void load(next);
    for (const [n, loading] of cache.current) {
      if (n === number || n === next) continue;
      cache.current.delete(n);
      void loading.then((p) => p?.urls.forEach((url) => URL.revokeObjectURL(url)));
    }
    return () => { live = false; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [callId, guestCode, number, next]);
  useEffect(() => {
    const kept = cache.current;
    return () => { for (const loading of kept.values()) void loading.then((p) => p?.urls.forEach((url) => URL.revokeObjectURL(url))); kept.clear(); };
  }, []);

  // Until the part of this moment is here, the one before stays with its last picture.
  const ready = loaded !== null && loaded.number === number;
  const current = loaded?.part ?? null;
  const shownPart = parts.find((p) => p.number === loaded?.number);
  const within = !shownPart ? 0 : ready ? at - shownPart.startMs : shownPart.durationMs - 1;
  const latest = useRef({ at, onTime, end: 0, startMs: 0 });
  latest.current = { at, onTime, end: part ? part.startMs + part.durationMs : at, startMs: part?.startMs ?? at };

  // The event's clock runs while a part is there to play; one that could not be fetched is passed over.
  useEffect(() => {
    if (!playing || !ready || number === null) return;
    if (current === null) { onTime(latest.current.end); return; }
    let before = performance.now();
    let frame = 0;
    const tick = () => {
      const now = performance.now();
      const { at: from, end, startMs } = latest.current;
      const to = Math.min(end, Math.max(from, startMs) + now - before);
      before = now;
      if (to >= end) keepPictures(elements.current, last.current);
      latest.current.at = to;
      latest.current.onTime(to);
      if (to < end) frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [playing, ready, number, current]);

  const streams = useMemo(() => current?.manifest.streams ?? [], [current]);
  useEffect(() => {
    for (const s of streams) {
      const el = elements.current.get(s.id);
      if (!el) continue;
      const to = within - s.offsetMs;
      if (to < 0 || to > s.durationMs) { if (!el.paused) el.pause(); continue; }
      if (Math.abs(el.currentTime - to / 1000) > 0.3) el.currentTime = to / 1000;
      if (playing && ready && el.paused) void el.play().catch(() => undefined);
      if (!(playing && ready) && !el.paused) el.pause();
    }
  }, [streams, within, playing, ready]);
  useEffect(() => {
    for (const el of elements.current.values()) {
      const sink = el as HTMLMediaElement & { setSinkId?: (id: string) => Promise<void>; sinkId?: string };
      if (el.tagName === "AUDIO" && sink.setSinkId && (speaker || sink.sinkId)) void sink.setSinkId(speaker).catch(() => undefined);
    }
  }, [speaker, streams]);

  const events = current?.manifest.events ?? [];
  const stage = namedAt(events, "stage", within), sharing = namedAt(events, "screens", within);
  const seen = streams.filter((s) => s.kind === "screen" ? sharing.includes(s.participant) : s.kind === "camera" && stage.includes(s.participant));
  const ref = (id: string) => (el: HTMLMediaElement | null) => { if (el) elements.current.set(id, el); else elements.current.delete(id); };
  const hasScreen = seen.some((s) => s.kind === "screen");
  return <div className={`bc-call-rewound${hasScreen ? " has-screen" : ""}`} aria-label={t("townHall.rewound")} role="region" data-count={seen.length}>
    {!ready && <p role="status">{t("app.loading")}</p>}
    {ready && seen.length === 0 && <p role="status">{t("townHall.noPicture")}</p>}
    {streams.filter((s) => s.kind !== "audio").map((s) => <figure key={`${loaded?.number}-${s.id}`} hidden={!seen.includes(s)} className={s.kind === "screen" ? "is-screen" : undefined}>
      <video ref={ref(s.id)} src={current?.urls.get(s.file)} poster={last.current.get(s.id)} muted playsInline preload="auto" data-stream={s.id}
        aria-label={t(s.kind === "screen" ? "townHall.screenOf" : "townHall.cameraOf", { name: nameOf(s.participant) })} />
      <figcaption>{nameOf(s.participant)}</figcaption>
    </figure>)}
    {streams.filter((s) => s.kind === "audio").map((s) => <audio key={`${loaded?.number}-${s.id}`} ref={ref(s.id)} src={current?.urls.get(s.file)} muted={muted} preload="auto" />)}
  </div>;
}

function keepPictures(elements: Map<string, HTMLMediaElement>, into: Map<string, string>) {
  for (const [id, el] of elements) {
    if (!(el instanceof HTMLVideoElement) || el.videoWidth === 0) continue;
    const canvas = document.createElement("canvas");
    canvas.width = el.videoWidth;
    canvas.height = el.videoHeight;
    canvas.getContext("2d")?.drawImage(el, 0, 0);
    into.set(id, canvas.toDataURL("image/jpeg", 0.8));
  }
}
