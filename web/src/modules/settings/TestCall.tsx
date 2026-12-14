import { Button } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { DevicePrefs } from "../../media/devicePrefs";

/** How long the test records me (BlueChat's choice). */
export const TEST_SECONDS = 5;

type Phase = "idle" | "recording" | "playing" | "failed";

/**
 * A test call (T-483): BlueChat records a few seconds from the chosen microphone, then plays them back on the chosen speaker, and the
 * recording is dropped. Microsoft Q&A answers on Teams' "Make a test call" in Settings > Devices (read 2026-12-14): record a short
 * message, it is played back, and it is deleted after the call. All in this browser: nothing is sent anywhere.
 */
export function TestCall({ prefs }: { prefs: DevicePrefs }) {
  const { t } = useTranslation();
  const [phase, setPhase] = useState<Phase>("idle");
  const [left, setLeft] = useState(TEST_SECONDS);
  const cleanup = useRef<() => void>(() => undefined);
  const phaseRef = useRef(phase);
  phaseRef.current = phase;
  useEffect(() => () => cleanup.current(), []);
  const supported = typeof MediaRecorder !== "undefined" && typeof navigator.mediaDevices?.getUserMedia === "function";

  const start = async () => {
    let stream: MediaStream;
    try {
      stream = await navigator.mediaDevices.getUserMedia({
        audio: { noiseSuppression: prefs.noiseSuppression, echoCancellation: true, ...(prefs.microphone ? { deviceId: { ideal: prefs.microphone } } : {}) },
      });
    } catch {
      setPhase("failed");
      return;
    }
    const chunks: Blob[] = [];
    const recorder = new MediaRecorder(stream);
    let timer = 0;
    let url = "";
    let player: HTMLAudioElement | null = null;
    cleanup.current = () => {
      window.clearInterval(timer);
      if (recorder.state !== "inactive") recorder.stop();
      stream.getTracks().forEach((track) => track.stop());
      player?.pause();
      if (url) URL.revokeObjectURL(url);
    };
    recorder.ondataavailable = (event) => { if (event.data.size > 0) chunks.push(event.data); };
    recorder.onstop = () => {
      window.clearInterval(timer);
      stream.getTracks().forEach((track) => track.stop());
      if (phaseRef.current !== "recording") return; // stopped by hand
      url = URL.createObjectURL(new Blob(chunks, { type: recorder.mimeType || "audio/webm" }));
      player = new Audio(url);
      const sink = player as HTMLAudioElement & { setSinkId?: (id: string) => Promise<void> };
      if (prefs.speaker && sink.setSinkId) void sink.setSinkId(prefs.speaker).catch(() => undefined);
      const done = () => { URL.revokeObjectURL(url); url = ""; setPhase("idle"); };
      player.onended = done;
      player.onerror = done;
      setPhase("playing");
      void Promise.resolve(player.play()).catch(done);
    };
    setLeft(TEST_SECONDS);
    setPhase("recording");
    recorder.start();
    const startedAt = Date.now();
    timer = window.setInterval(() => {
      const remaining = TEST_SECONDS - Math.floor((Date.now() - startedAt) / 1000);
      setLeft(Math.max(0, remaining));
      if (remaining <= 0 && recorder.state !== "inactive") recorder.stop();
    }, 250);
  };
  const stop = () => { setPhase("idle"); phaseRef.current = "idle"; cleanup.current(); };

  if (!supported) return null;
  return <div className="bc-devices-test">
    {phase === "idle" || phase === "failed"
      ? <Button onClick={() => void start()}>{t("devices.testCall")}</Button>
      : <Button onClick={stop}>{t("devices.testStop")}</Button>}
    <p role="status" className="bc-devices-test-status">
      {phase === "recording" ? t("devices.testRecording", { seconds: left }) : phase === "playing" ? t("devices.testPlaying")
        : phase === "failed" ? t("devices.failed") : t("devices.testHint")}
    </p>
  </div>;
}
