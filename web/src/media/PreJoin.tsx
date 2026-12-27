import { AudioMutedOutlined, AudioOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { CameraTouchChoices } from "./CameraTouchChoices";
import { touchPrefs, useTouchedCamera, type Touch } from "./cameraTouch";
import { DeviceTroubles } from "./DeviceTroubles";
import { openDevices, type OpenedDevices } from "./openDevices";
import { useMirror } from "./mirror";
import { MeetingThemeHeader } from "./MeetingThemeHeader";
import { themeStyle } from "../api/meetingThemes";
import { useMeetingTheme } from "./useMeetingTheme";
import { canChooseSpeaker, micConstraints, readDevicePrefs, saveDevicePrefs } from "./devicePrefs";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";

export interface PreJoinChoice {
  /** What was opened: with a microphone, a camera, both or neither (BUG-335). */
  media: MediaStream;
  micOn: boolean;
  cameraOn: boolean;
  /** The speaker to play the call on (an audiooutput device id); empty for the system's default. */
  speaker: string;
  /** "Don't use audio" (T-700): in muted, hearing nothing, until I turn my mic on. */
  noAudio?: boolean;
}

interface Devices { microphones: MediaDeviceInfo[]; cameras: MediaDeviceInfo[]; speakers: MediaDeviceInfo[] }


/**
 * Before joining a meeting (T-150): see myself, pick the microphone and camera, choose whether they start on or off, then
 * join. The stream opened here is the one the call uses, so the browser asks for the devices only once. A device that does not open is
 * said, with why, and never keeps me from joining (BUG-335).
 */
export function PreJoin({ title, conversationId, onJoin, onCancel }: { title: string; conversationId?: string; onJoin: (choice: PreJoinChoice) => void;
  onCancel: () => void }) {
  const { t } = useTranslation();
  // The meeting's theme (T-606): its colour, brand image and logo.
  const theme = useMeetingTheme(conversationId);
  const [stream, setStream] = useState<MediaStream | null>(null);
  const [devices, setDevices] = useState<Devices>({ microphones: [], cameras: [], speakers: [] });
  // The devices chosen in Settings > Devices (T-468) start here; a choice made here is kept for the next time too.
  const [prefs] = useState(readDevicePrefs);
  const [speaker, setSpeakerState] = useState<string>(prefs.speaker);
  const [microphone, setMicrophoneState] = useState<string>(prefs.microphone);
  const [camera, setCameraState] = useState<string>(prefs.camera);
  const setSpeaker = (value: string) => { setSpeakerState(value); saveDevicePrefs({ speaker: value }); };
  const setMicrophone = (value: string) => { setMicrophoneState(value); saveDevicePrefs({ microphone: value }); };
  const setCamera = (value: string) => { setCameraState(value); saveDevicePrefs({ camera: value }); };
  // Microsoft Support "Mute and unmute your mic in Microsoft Teams", read 2026-12-28: "Teams will remember the mic preference you set here
  // when you join future meetings." (T-1028)
  const [micOn, setMicOn] = useState(!prefs.joinMuted);
  // Audio for the meeting (T-700; Microsoft Support "Manage audio settings in Microsoft Teams meetings", read 2026-12-15: "Computer
  // audio" — "Your computer's default speaker and mic will be used during the meeting."; "Don't use audio" — "You'll join the meeting
  // muted."; back with "select Unmute in the Teams meeting controls").
  const [noAudio, setNoAudio] = useState(false);
  const [cameraOn, setCameraOn] = useState(true);
  const [trouble, setTrouble] = useState<Pick<OpenedDevices, "mic" | "camera">>({ mic: null, camera: null });
  /** Trying a device again that did not open. */
  const [attempt, setAttempt] = useState(0);
  const [opening, setOpening] = useState(true);
  const [askingLong, setAskingLong] = useState(false);
  const video = useRef<HTMLVideoElement>(null);
  const handedOver = useRef(false);

  // Open the chosen devices (the camera only while it is on); a device that fails leaves the other one working.
  useEffect(() => {
    let live = true;
    let opened: MediaStream | null = null;
    const audio = !noAudio && micConstraints(prefs, microphone);
    const videoWanted: MediaTrackConstraints | false = cameraOn
      && { width: { ideal: 1280 }, height: { ideal: 720 }, ...(camera ? { deviceId: { ideal: camera } } : {}) };
    setOpening(true);
    // The browser's question is easily missed: say it is there, and that joining does not need an answer.
    const asking = window.setTimeout(() => setAskingLong(true), 2000);
    const open = async () => {
      const result = await openDevices(audio, videoWanted);
      opened = result.media;
      window.clearTimeout(asking);
      if (!live) { if (!handedOver.current) opened.getTracks().forEach((track) => track.stop()); return; }
      setAskingLong(false);
      setOpening(false);
      setTrouble({ mic: result.mic, camera: result.camera });
      setStream(opened);
      // Labels are known once access is granted.
      const all = await (navigator.mediaDevices?.enumerateDevices?.() ?? Promise.resolve([])).catch(() => []);
      if (live) setDevices({ microphones: all.filter((d) => d.kind === "audioinput"), cameras: all.filter((d) => d.kind === "videoinput"),
        speakers: all.filter((d) => d.kind === "audiooutput") });
    };
    void open();
    return () => {
      live = false;
      window.clearTimeout(asking);
      if (!handedOver.current) opened?.getTracks().forEach((track) => track.stop());
    };
  }, [microphone, camera, cameraOn, attempt]); // "Don't use audio" closes the microphone by itself, below

  // What the others will see (T-989). The call takes the camera's own track and touches it up itself.
  const [touch, setTouchState] = useState<Touch>(touchPrefs);
  const setTouch = (value: Touch) => { setTouchState(value); saveDevicePrefs({ brighten: value.brighten, soften: value.soften }); };
  const opened = stream?.getVideoTracks()[0] ?? null;
  const seen = useTouchedCamera(opened, touch);
  useEffect(() => {
    if (video.current) video.current.srcObject = seen && seen !== opened ? new MediaStream([seen]) : opened ? stream : null;
  }, [stream, opened, seen]);

  // What there is to turn on: a device that did not open shows as off, and its button tries it again.
  const hasMic = stream !== null && stream.getAudioTracks().length > 0;
  const hasCamera = stream !== null && stream.getVideoTracks().length > 0;
  const micShown = micOn && !noAudio && trouble.mic === null;
  const cameraShown = cameraOn && trouble.camera === null;

  /** "Don't use audio" closes the microphone, or no longer asks for it; back to computer audio opens it again. */
  const useAudio = (use: boolean) => {
    if (use === !noAudio) return;
    setNoAudio(!use);
    setMicOn(use);
    if (use || opening || !stream) { setAttempt((n) => n + 1); return; }
    for (const track of [...stream.getAudioTracks()]) { track.stop(); stream.removeTrack(track); }
  };

  const join = (without = false) => {
    handedOver.current = !without;
    const media = without || !stream ? new MediaStream() : stream;
    media.getAudioTracks().forEach((track) => { track.enabled = micShown; });
    onJoin({ media, micOn: !without && micShown && hasMic, cameraOn: !without && cameraShown && hasCamera, speaker, noAudio });
  };

  const [mirrored, setMirrored] = useMirror();
  return (
    <section className="bc-call bc-prejoin" aria-label={t("call.prejoinTitle", { title })} style={themeStyle(theme) as React.CSSProperties | undefined}>
      <MeetingThemeHeader theme={theme} />
      <h1 className="bc-call-status">{title}</h1>
      <div className={`bc-prejoin-preview${mirrored ? "" : " is-unmirrored"}`}>
        {cameraShown && hasCamera ? <video ref={video} autoPlay playsInline muted aria-label={t("call.preview")} />
          : <p>{t("call.cameraIsOff")}</p>}
      </div>
      <fieldset className="bc-prejoin-audio">
        <legend>{t("call.audioFor")}</legend>
        <label><input type="radio" name="bc-prejoin-audio" checked={!noAudio} onChange={() => useAudio(true)} />{t("call.computerAudio")}</label>
        <label><input type="radio" name="bc-prejoin-audio" checked={noAudio} onChange={() => useAudio(false)} />{t("call.noAudio")}</label>
      </fieldset>
      <div className="bc-prejoin-devices">
        <label className="bc-prejoin-check"><input type="checkbox" checked={mirrored} onChange={(event) => setMirrored(event.target.checked)} />{t("call.mirror")}</label>
        <CameraTouchChoices touch={touch} onChange={setTouch} />
        <label>{t("call.microphone")}
          <select value={microphone} onChange={(event) => setMicrophone(event.target.value)}>
            <option value="">{t("call.defaultDevice")}</option>
            {devices.microphones.filter((d) => d.deviceId && d.deviceId !== "default").map((d, i) => (
              <option key={d.deviceId} value={d.deviceId}>{d.label || t("call.microphoneN", { n: i + 1 })}</option>))}
          </select>
        </label>
        {canChooseSpeaker && devices.speakers.length > 0 && <label>{t("call.speaker")}
          <select value={speaker} onChange={(event) => setSpeaker(event.target.value)}>
            <option value="">{t("call.defaultDevice")}</option>
            {devices.speakers.filter((d) => d.deviceId && d.deviceId !== "default").map((d, i) => (
              <option key={d.deviceId} value={d.deviceId}>{d.label || t("call.speakerN", { n: i + 1 })}</option>))}
          </select>
        </label>}
        <label>{t("call.camera")}
          <select value={camera} onChange={(event) => setCamera(event.target.value)}>
            <option value="">{t("call.defaultDevice")}</option>
            {devices.cameras.filter((d) => d.deviceId).map((d, i) => (
              <option key={d.deviceId} value={d.deviceId}>{d.label || t("call.cameraN", { n: i + 1 })}</option>))}
          </select>
        </label>
      </div>
      <DeviceTroubles mic={noAudio ? null : trouble.mic} camera={cameraOn ? trouble.camera : null} onRetry={opening ? undefined : () => setAttempt((n) => n + 1)} />
      {opening && askingLong && <div className="bc-call-trouble" role="status"><p>{t("call.trouble.waiting")}</p>
        <button type="button" onClick={() => join(true)}>{t("call.trouble.without")}</button></div>}
      <div className="bc-call-controls">
        <button type="button" aria-pressed={!micShown} aria-label={micShown ? t("call.mute") : t("call.unmute")} onClick={() => {
          if (noAudio) { useAudio(true); return; }
          setMicOn(!micShown);
          saveDevicePrefs({ joinMuted: micShown });
          if (!micShown && trouble.mic) setAttempt((n) => n + 1);
        }}>
          {micShown ? <AudioOutlined aria-hidden="true" /> : <AudioMutedOutlined aria-hidden="true" />}
        </button>
        <button type="button" aria-pressed={!cameraShown} aria-label={cameraShown ? t("call.cameraOff") : t("call.cameraOn")} onClick={() => {
          if (cameraOn && trouble.camera) setAttempt((n) => n + 1);
          else setCameraOn((on) => !on);
        }}>
          <VideoCameraOutlined aria-hidden="true" />
        </button>
        <button type="button" onClick={onCancel}>{t("call.cancelJoin")}</button>
        <button type="button" className="bc-primary" disabled={opening} onClick={() => join()}>{t("call.joinNow")}</button>
      </div>
    </section>
  );
}
