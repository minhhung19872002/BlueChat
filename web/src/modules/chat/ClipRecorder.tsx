import { Slider } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import "./ClipRecorder.css";
import { filmstrip } from "./clipFilmstrip";
import { canTrim, MIN_TRIM_SECONDS, trimBounds, trimClip } from "./clipTrim";

/** A clip is at most a minute long (Microsoft Support "Record a video or audio clip in Microsoft Teams", read 2026-12-14). */
export const CLIP_MAX_MS = 60_000;

const VIDEO_TYPES = ["video/webm;codecs=vp8,opus", "video/webm", "video/mp4"];
const AUDIO_TYPES = ["audio/webm;codecs=opus", "audio/webm", "audio/mp4"];

function recorderType(camera: boolean): string | undefined {
  const supported = typeof MediaRecorder.isTypeSupported === "function" ? MediaRecorder.isTypeSupported.bind(MediaRecorder) : () => false;
  return (camera ? VIDEO_TYPES : AUDIO_TYPES).find((type) => supported(type));
}

type Phase = "idle" | "recording" | "paused" | "done";

/**
 * Record a video or audio clip for a message (T-462; Microsoft Support "Record a video or audio clip in Microsoft Teams", read 2026-12-14):
 * "you can record up to a minute of video or audio"; "Start recording"; "You can pause and continue the recording as many times as you
 * need"; "Camera" turns on audio-only recording; the clip is reviewed, can be deleted to record again, and "Continue" puts it in the
 * message box to be sent. The clip goes as an ordinary attachment, played in the conversation. "Screen" records the screen instead of the
 * camera (T-464): "Start screen recording", then the screen or window to share; the microphone is recorded with it.
 */
export function ClipRecorder({ onDone, onClose, video: videoAllowed = true, audio: audioAllowed = true }: {
  onDone: (file: File) => void; onClose: () => void; video?: boolean; audio?: boolean;
}) {
  const { t } = useTranslation();
  const [camera, setCamera] = useState(videoAllowed);
  const [screen, setScreen] = useState(false);
  const canShareScreen = typeof navigator.mediaDevices?.getDisplayMedia === "function";
  const video = camera || screen;
  const [phase, setPhase] = useState<Phase>("idle");
  const [elapsed, setElapsed] = useState(0);
  const [clip, setClip] = useState<{ blob: Blob; url: string } | null>(null);
  const [failed, setFailed] = useState(false);
  const [ready, setReady] = useState(false);
  // A new take asks for the camera again (the last one was released when its recording stopped).
  const [take, setTake] = useState(0);
  // Trimming (T-465): the two points in seconds while choosing them, and whether the new clip is being made.
  const [trim, setTrim] = useState<{ from: number; to: number } | null>(null);
  const [trimming, setTrimming] = useState(false);
  const [trimFailed, setTrimFailed] = useState(false);
  const stream = useRef<MediaStream | null>(null);
  const recorder = useRef<MediaRecorder | null>(null);
  const live = useRef<HTMLVideoElement>(null);
  const review = useRef<HTMLVideoElement | HTMLAudioElement | null>(null);
  // Time recorded so far, without the pauses.
  const clock = useRef({ before: 0, since: 0 });

  // The camera (or the microphone alone) for this take; released when the take ends, the choice changes or the recorder closes.
  useEffect(() => {
    let gone = false;
    setFailed(false);
    setReady(false);
    // Recording the screen takes only the microphone here; the screen is chosen when the recording starts.
    navigator.mediaDevices.getUserMedia({ audio: true, video: camera && !screen }).then((media) => {
      if (gone) { media.getTracks().forEach((track) => track.stop()); return; }
      stream.current = media;
      setReady(true);
      if (live.current) {
        live.current.srcObject = media;
        try { void Promise.resolve(live.current.play()).catch(() => undefined); } catch { /* the view stays still; recording is unaffected */ }
      }
    }).catch(() => { if (!gone) setFailed(true); });
    return () => {
      gone = true;
      stream.current?.getTracks().forEach((track) => track.stop());
      stream.current = null;
    };
  }, [camera, screen, take]);

  useEffect(() => () => { if (clip) URL.revokeObjectURL(clip.url); }, [clip]);

  // The running time, and the stop at one minute.
  useEffect(() => {
    if (phase !== "recording") return;
    const timer = window.setInterval(() => {
      const total = clock.current.before + (Date.now() - clock.current.since);
      setElapsed(Math.min(total, CLIP_MAX_MS));
      if (total >= CLIP_MAX_MS) recorder.current?.stop();
    }, 200);
    return () => window.clearInterval(timer);
  }, [phase]);

  const start = async () => {
    const microphone = stream.current;
    if (!microphone) return;
    let shared: MediaStream | null = null;
    if (screen) {
      try {
        shared = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false });
      } catch {
        return; // the person did not pick anything to share
      }
    }
    const media = shared ? new MediaStream([...shared.getVideoTracks(), ...microphone.getAudioTracks()]) : microphone;
    const type = recorderType(video);
    const next = type ? new MediaRecorder(media, { mimeType: type }) : new MediaRecorder(media);
    const chunks: Blob[] = [];
    next.ondataavailable = (event) => { if (event.data.size > 0) chunks.push(event.data); };
    next.onstop = () => {
      const blob = new Blob(chunks, { type: (next.mimeType || type || (video ? "video/webm" : "audio/webm")).split(";")[0] });
      setClip({ blob, url: URL.createObjectURL(blob) });
      setPhase("done");
      media.getTracks().forEach((track) => track.stop());
      microphone.getTracks().forEach((track) => track.stop());
    };
    // Sharing stopped from the browser's own bar ends the recording too.
    shared?.getVideoTracks()[0]?.addEventListener("ended", () => { if (next.state !== "inactive") stopRef.current(); });
    recorder.current = next;
    clock.current = { before: 0, since: Date.now() };
    setElapsed(0);
    next.start(1000);
    setPhase("recording");
  };
  const pause = () => {
    recorder.current?.pause();
    clock.current.before += Date.now() - clock.current.since;
    setPhase("paused");
  };
  const resume = () => {
    recorder.current?.resume();
    clock.current.since = Date.now();
    setPhase("recording");
  };
  const stop = () => {
    if (phase === "recording") clock.current.before += Date.now() - clock.current.since;
    setElapsed(Math.min(clock.current.before, CLIP_MAX_MS));
    recorder.current?.stop();
  };
  const stopRef = useRef(stop);
  stopRef.current = stop;
  const length = Math.round(elapsed / 100) / 10; // seconds, to a tenth
  // Frames along the clip above the trim bar (T-859), made once trimming starts; an audio clip has none.
  const [frames, setFrames] = useState<string[]>([]);
  const trimOpen = trim !== null;
  useEffect(() => {
    if (!trimOpen || !video || !clip) { setFrames([]); return; }
    let live = true;
    void filmstrip(clip.url, length).then((made) => { if (live) setFrames(made); }).catch(() => { if (live) setFrames([]); });
    return () => { live = false; };
  }, [trimOpen, video, clip, length]);
  const confirmTrim = async () => {
    const bounds = trim && trimBounds(trim.from, trim.to, length);
    if (!clip || !bounds) return;
    setTrimming(true);
    setTrimFailed(false);
    try {
      const blob = await trimClip(clip.blob, video, bounds.from, bounds.to);
      setClip({ blob, url: URL.createObjectURL(blob) });
      setElapsed(Math.round((bounds.to - bounds.from) * 1000));
      setTrim(null);
    } catch {
      setTrimFailed(true);
    } finally {
      setTrimming(false);
    }
  };
  const again = () => { setTrim(null); setClip(null); setElapsed(0); setPhase("idle"); setTake((n) => n + 1); };
  const finish = () => {
    if (!clip) return;
    const extension = clip.blob.type.endsWith("mp4") ? "mp4" : "webm";
    const stamp = new Date().toISOString().slice(0, 19).replace(/[:T]/g, "-");
    onDone(new File([clip.blob], `${screen ? "screen" : camera ? "video" : "audio"}-clip-${stamp}.${extension}`, { type: clip.blob.type }));
    onClose();
  };
  const close = () => {
    if (recorder.current && recorder.current.state !== "inactive") { recorder.current.onstop = null; recorder.current.stop(); }
    onClose();
  };
  const seconds = Math.floor(elapsed / 1000);
  const time = `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")} / 1:00`;

  return (
    <div className="bc-clip-recorder" role="dialog" aria-label={t("clip.title")} onKeyDown={(event) => {
      if (event.key === "Escape") { event.stopPropagation(); event.preventDefault(); close(); }
    }}>
      <h3>{t("clip.title")}</h3>
      {trimFailed && <p role="alert">{t("clip.trimFailed")}</p>}
      {failed && <p role="alert">{t(camera ? "clip.noCamera" : "clip.noMicrophone")}</p>}
      {phase !== "done" && screen && <p className="bc-clip-audio">{t("clip.screenNote")}</p>}
      {phase !== "done" && camera && !screen && <video ref={live} className="bc-clip-view" muted playsInline aria-label={t("clip.preview")} />}
      {phase !== "done" && !camera && !screen && <p className="bc-clip-audio">{t("clip.audioOnly")}</p>}
      {phase === "done" && clip && (video
        ? <video ref={(element) => { review.current = element; }} className="bc-clip-view" src={clip.url} controls playsInline aria-label={t("clip.review")} />
        : <audio ref={(element) => { review.current = element; }} src={clip.url} controls aria-label={t("clip.review")} />)}
      <p className="bc-clip-time" aria-live="polite">{time}</p>
      <div className="bc-clip-actions">
        {phase === "idle" && <>
          {!screen && videoAllowed && audioAllowed && <button type="button" aria-pressed={camera} onClick={() => setCamera((on) => !on)}>{t("clip.camera")}</button>}
          {canShareScreen && videoAllowed && <button type="button" aria-pressed={screen} onClick={() => setScreen((on) => !on)}>{t("clip.screen")}</button>}
          <button type="button" className="bc-primary" disabled={failed || !ready} onClick={() => void start()}>{t(screen ? "clip.startScreen" : "clip.start")}</button>
        </>}
        {phase === "recording" && <button type="button" onClick={pause}>{t("clip.pause")}</button>}
        {phase === "paused" && <button type="button" onClick={resume}>{t("clip.resume")}</button>}
        {(phase === "recording" || phase === "paused") && <button type="button" className="bc-primary" onClick={stop}>{t("clip.stop")}</button>}
        {phase === "done" && !trim && <>
          <button type="button" onClick={again}>{t("clip.again")}</button>
          {canTrim() && length >= 2 * MIN_TRIM_SECONDS && <button type="button" onClick={() => setTrim({ from: 0, to: length })}>{t("clip.trim")}</button>}
          <button type="button" className="bc-primary" onClick={finish}>{t("clip.continue")}</button>
        </>}
        {phase === "done" && trim && <>
          {/* Drag the two ends (T-472); the clip shows the frame at the end being moved. The boxes below stay for exact values. */}
          {frames.length > 0 && <div className="bc-clip-filmstrip" aria-hidden="true">{frames.map((frame, index) => <img key={index} src={frame} alt="" />)}</div>}
          <Slider className="bc-clip-trim-range" range min={0} max={length} step={0.1} value={[trim.from, trim.to]} disabled={trimming}
            ariaLabelForHandle={[t("clip.trimFrom"), t("clip.trimTo")]} tooltip={{ formatter: (value) => `${(value ?? 0).toFixed(1)} s` }}
            onChange={([from, to]) => {
              const moved = from !== trim.from ? from : to;
              setTrim({ from: from!, to: to! });
              if (review.current && Number.isFinite(moved)) { review.current.pause(); review.current.currentTime = moved!; }
            }} />
          <label>{t("clip.trimFrom")} <input type="number" min={0} max={length} step={0.1} value={trim.from} disabled={trimming}
            onChange={(event) => setTrim({ ...trim, from: Number(event.target.value) })} /></label>
          <label>{t("clip.trimTo")} <input type="number" min={0} max={length} step={0.1} value={trim.to} disabled={trimming}
            onChange={(event) => setTrim({ ...trim, to: Number(event.target.value) })} /></label>
          <button type="button" className="bc-primary" disabled={trimming || !trimBounds(trim.from, trim.to, length)} onClick={() => void confirmTrim()}>
            {t(trimming ? "clip.trimming" : "clip.confirmTrim")}</button>
          <button type="button" disabled={trimming} onClick={() => setTrim(null)}>{t("clip.trimBack")}</button>
        </>}
        <button type="button" onClick={close}>{t("clip.cancel")}</button>
      </div>
    </div>
  );
}
