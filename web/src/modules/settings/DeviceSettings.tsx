import { Button, Card, Form, Select, Switch } from "antd";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { canChooseSpeaker, canRingElsewhere, micConstraints, readDevicePrefs, saveDevicePrefs, type DevicePrefs } from "../../media/devicePrefs";
import { canTouch, useTouchedCamera } from "../../media/cameraTouch";
import { useMirror } from "../../media/mirror";
import { TestCall } from "./TestCall";
import "./DeviceSettings.css";

interface Devices { microphones: MediaDeviceInfo[]; cameras: MediaDeviceInfo[]; speakers: MediaDeviceInfo[] }

/**
 * Settings > Devices (T-468; Microsoft Support "Manage your device settings in Microsoft Teams", read 2026-12-14): "choosing your primary
 * audio device, Speaker, and Microphone from their dropdown menus", "Noise suppression", "Choose your preferred Camera device" and "See a
 * preview of your video". The devices are asked for only when the person checks them, so opening Settings never starts the camera; the
 * microphone shows its level while checking. Mirroring my video (T-356) is here too.
 */
export function DeviceSettings() {
  const { t } = useTranslation();
  const [prefs, setPrefs] = useState<DevicePrefs>(readDevicePrefs);
  const [devices, setDevices] = useState<Devices>({ microphones: [], cameras: [], speakers: [] });
  const [checking, setChecking] = useState(false);
  const [failed, setFailed] = useState(false);
  const [level, setLevel] = useState(0);
  const [mirrored, setMirrored] = useMirror();
  const video = useRef<HTMLVideoElement>(null);
  const [camera, setCamera] = useState<MediaStreamTrack | null>(null);
  const change = (value: Partial<DevicePrefs>) => setPrefs(saveDevicePrefs(value));

  const list = async () => {
    const all = await navigator.mediaDevices?.enumerateDevices().catch(() => []) ?? [];
    setDevices({ microphones: all.filter((d) => d.kind === "audioinput" && d.deviceId), cameras: all.filter((d) => d.kind === "videoinput" && d.deviceId),
      speakers: all.filter((d) => d.kind === "audiooutput" && d.deviceId) });
  };
  useEffect(() => { void list(); }, []);

  // While checking: the chosen camera in the preview and the chosen microphone's level.
  useEffect(() => {
    if (!checking) return;
    let live = true;
    let stream: MediaStream | null = null;
    let audio: AudioContext | null = null;
    let frame = 0;
    void (async () => {
      try {
        stream = await navigator.mediaDevices.getUserMedia({
          audio: micConstraints(prefs),
          video: prefs.camera ? { deviceId: { ideal: prefs.camera } } : true,
        });
      } catch {
        if (live) setFailed(true);
        return;
      }
      if (!live) { stream.getTracks().forEach((track) => track.stop()); return; }
      setFailed(false);
      void list(); // names are known once access is granted
      setCamera(stream.getVideoTracks()[0] ?? null);
      if (typeof AudioContext !== "undefined" && stream.getAudioTracks().length > 0) {
        audio = new AudioContext();
        const analyser = audio.createAnalyser();
        analyser.fftSize = 512;
        audio.createMediaStreamSource(stream).connect(analyser);
        const samples = new Uint8Array(analyser.fftSize);
        const tick = () => {
          analyser.getByteTimeDomainData(samples);
          let peak = 0;
          for (const sample of samples) peak = Math.max(peak, Math.abs(sample - 128));
          setLevel(Math.min(1, peak / 64));
          frame = window.requestAnimationFrame(tick);
        };
        tick();
      }
    })();
    return () => {
      live = false;
      window.cancelAnimationFrame(frame);
      void audio?.close();
      setCamera(null);
      stream?.getTracks().forEach((track) => track.stop());
      setLevel(0);
    };
  }, [checking, prefs.microphone, prefs.camera, prefs.noiseSuppression, prefs.autoGain]);

  // The preview shows the camera as the others will see it, touched up (T-989).
  const seen = useTouchedCamera(camera, prefs);
  useEffect(() => {
    if (!video.current) return;
    video.current.srcObject = seen ? new MediaStream([seen]) : null;
    if (!seen) return;
    try { void Promise.resolve(video.current.play()).catch(() => undefined); } catch { /* the preview stays still */ }
  }, [seen]);

  const options = (items: MediaDeviceInfo[], numbered: string) => [
    { value: "", label: t("devices.systemDefault") },
    ...items.filter((d) => d.deviceId !== "default").map((d, i) => ({ value: d.deviceId, label: d.label || t(numbered, { n: i + 1 }) })),
  ];
  return <Card id="devices" title={<h2 className="bc-card-title">{t("devices.title")}</h2>}>
    {canChooseSpeaker && <Form.Item label={t("devices.speaker")}>
      <Select aria-label={t("devices.speaker")} value={prefs.speaker} options={options(devices.speakers, "call.speakerN")} onChange={(speaker) => change({ speaker })} />
    </Form.Item>}
    {/* Secondary ringer (T-773): "set one as your secondary ringer so it rings when a call comes in". */}
    {canRingElsewhere && <Form.Item label={t("devices.secondaryRinger")}>
      <Select aria-label={t("devices.secondaryRinger")} value={prefs.secondaryRinger}
        options={[{ value: "", label: t("devices.noSecondaryRinger") }, ...options(devices.speakers, "call.speakerN").slice(1)]}
        onChange={(secondaryRinger) => change({ secondaryRinger })} />
    </Form.Item>}
    <Form.Item label={t("devices.microphone")}>
      <Select aria-label={t("devices.microphone")} value={prefs.microphone} options={options(devices.microphones, "call.microphoneN")} onChange={(microphone) => change({ microphone })} />
    </Form.Item>
    <Form.Item label={t("devices.noiseSuppression")}>
      <Switch aria-label={t("devices.noiseSuppression")} checked={prefs.noiseSuppression && !prefs.musicMode} disabled={prefs.musicMode}
        onChange={(noiseSuppression) => change({ noiseSuppression })} />
    </Form.Item>
    {/* T-1029; Microsoft Support "Manage audio settings in Microsoft Teams meetings", read 2026-12-28: "Turn on the Automatically adjust mic
        sensitivity toggle to ensure everyone hears you at a level volume during a meeting." */}
    <Form.Item label={t("devices.autoGain")} extra={t("devices.autoGainHelp")}>
      <Switch aria-label={t("devices.autoGain")} checked={prefs.autoGain && !prefs.musicMode} disabled={prefs.musicMode} onChange={(autoGain) => change({ autoGain })} />
    </Form.Item>
    {/* High-fidelity music mode (T-499): for playing music, not for talking (it uses more bandwidth). */}
    {/* Spatial audio (T-587; Microsoft Support "Spatial audio in Microsoft Teams meetings", read 2026-12-15: Settings > Devices >
        Audio settings, "Spatial audio" toggle; "applied to all future Teams meetings"). */}
    <Form.Item label={t("devices.spatialAudio")} extra={t("devices.spatialAudioHelp")}>
      <Switch aria-label={t("devices.spatialAudio")} checked={prefs.spatialAudio} onChange={(spatialAudio) => change({ spatialAudio })} />
    </Form.Item>
    <Form.Item label={t("devices.musicMode")} extra={t("devices.musicModeHelp")}>
      <Switch aria-label={t("devices.musicMode")} checked={prefs.musicMode} onChange={(musicMode) => change({ musicMode })} />
    </Form.Item>
    {prefs.musicMode && <Form.Item label={t("devices.echoCancellation")} extra={t("devices.echoCancellationHelp")}>
      <Switch aria-label={t("devices.echoCancellation")} checked={prefs.echoCancellation} onChange={(echoCancellation) => change({ echoCancellation })} />
    </Form.Item>}
    <TestCall prefs={prefs} />
    <Form.Item label={t("devices.camera")}>
      <Select aria-label={t("devices.camera")} value={prefs.camera} options={options(devices.cameras, "call.cameraN")} onChange={(camera) => change({ camera })} />
    </Form.Item>
    <Form.Item label={t("call.mirror")}>
      <Switch aria-label={t("call.mirror")} checked={mirrored} onChange={setMirrored} />
    </Form.Item>
    {canTouch() && <>
      <Form.Item label={t("call.brighten")} extra={t("call.brightenHint")}>
        <Switch aria-label={t("call.brighten")} checked={prefs.brighten} onChange={(brighten) => change({ brighten })} />
      </Form.Item>
      <Form.Item label={t("call.soften")} extra={t("call.softenHint")}>
        <Switch aria-label={t("call.soften")} checked={prefs.soften} onChange={(soften) => change({ soften })} />
      </Form.Item>
    </>}
    <Button onClick={() => setChecking((on) => !on)} aria-pressed={checking}>{t(checking ? "devices.stopCheck" : "devices.check")}</Button>
    {failed && <p role="alert">{t("devices.failed")}</p>}
    {checking && !failed && <div className="bc-devices-check">
      <video ref={video} className={`bc-devices-preview${mirrored ? " is-mirrored" : ""}`} muted playsInline aria-label={t("devices.preview")} />
      <div className="bc-devices-level" role="meter" aria-label={t("devices.level")} aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(level * 100)}>
        <span style={{ inlineSize: `${Math.round(level * 100)}%` }} />
      </div>
    </div>}
  </Card>;
}
