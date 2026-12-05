import { DownloadOutlined, PauseOutlined, CaretRightOutlined } from "@ant-design/icons";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useParams } from "react-router-dom";
import { request } from "../../api/client";
import { config } from "../../config";
import { callDuration } from "../../media/duration";
import "./RecordingPage.css";

interface RecordedStream { id: string; kind: "audio" | "camera" | "screen"; participant: string; file: string; offsetMs: number; durationMs: number; frames: number }
interface Recording {
  id: string; callId: string; conversationId: string; status: number; startedAt: string; endedAt: string | null; durationMs: number;
  manifest: { version?: number; durationMs?: number; streams?: RecordedStream[] };
}

/** Recording states as numbered by the server. */
const Ready = 2;
const SPEEDS = [0.5, 1, 1.5, 2] as const;

/** Where a recorded stream should be at a time on the recording's timeline, or null while it has not started or has ended. */
export function streamTime(stream: Pick<RecordedStream, "offsetMs" | "durationMs">, timelineMs: number): number | null {
  const at = timelineMs - stream.offsetMs;
  return at < 0 || at > stream.durationMs ? null : at / 1000;
}

/**
 * The recording player (T-175, spec §6.7): every person's camera, shared screen and voice from their own files, played
 * together on one timeline (each file starts at its offset in the manifest), with seeking, speeds and each stream to
 * download. A shared screen, while there is one, is shown large. Streams are kept within 0.3 s of the timeline.
 */
export default function RecordingPage() {
  const { t, i18n } = useTranslation();
  const { id = "" } = useParams();
  const recording = useQuery({ queryKey: ["recording", id], queryFn: () => request<Recording>("GET", `/api/v1/recordings/${id}`), retry: false });
  const streams = useMemo(() => recording.data?.manifest.streams ?? [], [recording.data]);
  const total = recording.data?.manifest.durationMs ?? recording.data?.durationMs ?? 0;
  const [time, setTime] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(1);
  const elements = useRef(new Map<string, HTMLMediaElement>());
  const clock = useRef({ at: 0, from: 0 });

  const fileUrl = (file: string) => `${config().apiUrl}/api/v1/recordings/${id}/files/${encodeURIComponent(file)}`;
  const crossOrigin = useMemo(() => {
    try {
      return new URL(config().apiUrl || window.location.origin, window.location.href).origin === window.location.origin ? undefined : "use-credentials";
    } catch {
      return undefined;
    }
  }, []);

  // The timeline runs on the page's clock; every element follows it.
  useEffect(() => {
    if (!playing) return;
    clock.current = { at: performance.now(), from: time };
    let frame = 0;
    const tick = () => {
      const next = Math.min(total, clock.current.from + (performance.now() - clock.current.at) * speed);
      setTime(next);
      if (next >= total) setPlaying(false);
      else frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
    // The clock restarts from where it is when playing or the speed changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [playing, speed, total]);

  useEffect(() => {
    for (const stream of streams) {
      const el = elements.current.get(stream.id);
      if (!el) continue;
      const at = streamTime(stream, time);
      el.playbackRate = speed;
      if (at === null) {
        if (!el.paused) el.pause();
        continue;
      }
      if (Math.abs(el.currentTime - at) > 0.3) el.currentTime = at;
      if (playing && el.paused) void el.play().catch(() => undefined);
      if (!playing && !el.paused) el.pause();
    }
  }, [time, playing, speed, streams]);

  if (recording.isError) return <section className="bc-recording"><h1>{t("recording.notFound")}</h1></section>;
  const r = recording.data;
  if (!r) return <section className="bc-recording"><p>{t("app.loading")}</p></section>;
  if (r.status !== Ready) return <section className="bc-recording"><h1>{t("recording.title")}</h1><p>{t("recording.notReady")}</p></section>;

  const visible = streams.filter((s) => s.kind !== "audio");
  const screen = visible.find((s) => s.kind === "screen" && streamTime(s, time) !== null);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "full", timeStyle: "short" }).format(new Date(r.startedAt));
  const seek = (ms: number) => { setTime(ms); clock.current = { at: performance.now(), from: ms }; };

  return (
    <section className="bc-recording" aria-label={t("recording.title")}>
      <header>
        <h1>{t("recording.title")}</h1>
        <p>{when} · {callDuration(Math.round(total / 1000))}</p>
      </header>
      <div className={`bc-recording-stage${screen ? " has-screen" : ""}`}>
        {visible.map((s) => (
          <figure key={s.id} className={s === screen ? "is-screen" : s.kind === "screen" ? "is-hidden" : ""} hidden={streamTime(s, time) === null && s.kind === "screen"}>
            <video ref={(el) => { if (el) elements.current.set(s.id, el); else elements.current.delete(s.id); }} src={fileUrl(s.file)} muted playsInline
              preload="auto" crossOrigin={crossOrigin} aria-label={t(s.kind === "screen" ? "recording.screen" : "recording.camera")} />
            <figcaption>{t(s.kind === "screen" ? "recording.screen" : "recording.camera")}</figcaption>
          </figure>
        ))}
        {streams.filter((s) => s.kind === "audio").map((s) => (
          <audio key={s.id} ref={(el) => { if (el) elements.current.set(s.id, el); else elements.current.delete(s.id); }} src={fileUrl(s.file)} preload="auto"
            crossOrigin={crossOrigin} />
        ))}
      </div>
      <div className="bc-recording-controls">
        <button type="button" aria-label={t(playing ? "recording.pause" : "recording.play")} onClick={() => { if (time >= total) seek(0); setPlaying((p) => !p); }}>
          {playing ? <PauseOutlined aria-hidden="true" /> : <CaretRightOutlined aria-hidden="true" />}
        </button>
        <span>{callDuration(Math.floor(time / 1000))}</span>
        <input type="range" min={0} max={Math.max(1, total)} step={100} value={time} aria-label={t("recording.position")}
          onChange={(e) => seek(Number(e.target.value))} />
        <span>{callDuration(Math.round(total / 1000))}</span>
        <label>{t("recording.speed")}
          <select value={speed} onChange={(e) => setSpeed(Number(e.target.value))}>
            {SPEEDS.map((s) => <option key={s} value={s}>{s}×</option>)}
          </select>
        </label>
      </div>
      <details className="bc-recording-files">
        <summary>{t("recording.files")}</summary>
        <ul>
          {streams.map((s) => (
            <li key={s.id}><a href={fileUrl(s.file)} download={s.file}><DownloadOutlined aria-hidden="true" /> {t(`recording.kind_${s.kind}`)} · {s.file}</a>
              {" "}<small>{callDuration(Math.round(s.durationMs / 1000))}</small></li>
          ))}
        </ul>
      </details>
    </section>
  );
}
