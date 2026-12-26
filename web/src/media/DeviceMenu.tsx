import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { CameraTouchChoices } from "./CameraTouchChoices";
import type { Touch } from "./cameraTouch";
import { canChooseSpeaker, readDevicePrefs } from "./devicePrefs";

/**
 * The dropdowns beside Mic and Camera in a call (T-678; Microsoft Support "Use meeting controls in Microsoft Teams", read 2026-12-15:
 * "Select the dropdown arrow next to Mic to adjust your sound settings"; "Select the dropdown arrow next to Camera to preview your
 * video, change your background, and more"). Sound: the microphone, the speaker where the browser can route sound, and music mode.
 * Video: the camera, its touch-ups (T-989) and a preview of my own video. Background effects are out of scope (spec §11).
 */
export function DeviceMenu({ kind, speaker, onMicrophone, onSpeaker, onCamera, onTouch, mirrored = true, musicMode, onMusicMode, onNoiseSuppression, musicLocked = false, preview, onClose }: {
  kind: "audio" | "video";
  speaker?: string;
  onMicrophone?: (deviceId: string) => void;
  onSpeaker?: (deviceId: string) => void;
  onCamera?: (deviceId: string) => void;
  onTouch?: (touch: Touch) => void;
  /** Whether I see myself as in a mirror (T-356). */
  mirrored?: boolean;
  musicMode?: boolean;
  onMusicMode?: (on: boolean) => void;
  /** Noise suppression (T-990); music mode has none. */
  onNoiseSuppression?: (on: boolean) => void;
  /** Neither can change while my screen's sound is mixed into my microphone. */
  musicLocked?: boolean;
  /** My own video, shown while the camera menu is open. */
  preview?: MediaStream | null;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [devices, setDevices] = useState<MediaDeviceInfo[]>([]);
  const [chosen, setChosen] = useState(() => readDevicePrefs());
  const box = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    let live = true;
    void navigator.mediaDevices?.enumerateDevices?.().then((list) => { if (live) setDevices(list); }).catch(() => undefined);
    return () => { live = false; };
  }, []);
  useEffect(() => {
    if (video.current && preview) video.current.srcObject = preview;
  }, [preview]);
  useEffect(() => {
    box.current?.querySelector<HTMLElement>("select, input")?.focus();
    const onKey = (event: KeyboardEvent) => { if (event.key === "Escape") { event.preventDefault(); onClose(); } };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const of = (type: MediaDeviceKind) => devices.filter((device) => device.kind === type && device.deviceId);
  const label = (device: MediaDeviceInfo, index: number) => device.label || `${t(device.kind === "videoinput" ? "devices.camera" : device.kind === "audioinput" ? "devices.microphone" : "devices.speaker")} ${index + 1}`;
  const choice = (id: string, name: string, type: MediaDeviceKind, value: string, pick: (deviceId: string) => void) =>
    <label htmlFor={id}>{name}
      <select id={id} value={value} onChange={(event) => pick(event.target.value)}>
        <option value="">{t("devices.systemDefault")}</option>
        {of(type).map((device, index) => <option key={device.deviceId} value={device.deviceId}>{label(device, index)}</option>)}
      </select>
    </label>;
  return <div ref={box} className="bc-call-device-menu" role="dialog" aria-label={t(kind === "audio" ? "call.soundSettings" : "call.videoSettings")}>
    {kind === "audio" ? <>
      {choice("bc-call-mic", t("devices.microphone"), "audioinput", chosen.microphone, (deviceId) => {
        setChosen((current) => ({ ...current, microphone: deviceId }));
        onMicrophone?.(deviceId);
      })}
      {canChooseSpeaker && choice("bc-call-speaker", t("devices.speaker"), "audiooutput", speaker ?? chosen.speaker, (deviceId) => {
        setChosen((current) => ({ ...current, speaker: deviceId }));
        onSpeaker?.(deviceId);
      })}
      {onNoiseSuppression && <label><input type="checkbox" checked={chosen.noiseSuppression && musicMode !== true} disabled={musicLocked || musicMode === true}
        onChange={(event) => {
          setChosen((current) => ({ ...current, noiseSuppression: event.target.checked }));
          onNoiseSuppression(event.target.checked);
        }} />{t("devices.noiseSuppression")}</label>}
      {onMusicMode && <label><input type="checkbox" checked={musicMode === true} disabled={musicLocked}
        onChange={(event) => onMusicMode(event.target.checked)} />{t("devices.musicMode")}</label>}
    </> : <>
      {choice("bc-call-camera", t("devices.camera"), "videoinput", chosen.camera, (deviceId) => {
        setChosen((current) => ({ ...current, camera: deviceId }));
        onCamera?.(deviceId);
      })}
      {onTouch && <CameraTouchChoices touch={chosen} onChange={({ brighten, soften }) => {
        setChosen((current) => ({ ...current, brighten, soften }));
        onTouch({ brighten, soften });
      }} />}
      {preview && preview.getVideoTracks().length > 0
        ? <video ref={video} className={`bc-call-device-preview${mirrored ? "" : " is-unmirrored"}`} aria-label={t("devices.preview")} autoPlay muted playsInline />
        : <p className="bc-call-device-note">{t("call.cameraOffPreview")}</p>}
    </>}
  </div>;
}
