/**
 * The devices chosen in Settings > Devices (T-468), kept on this device: a microphone, camera or speaker of one computer means nothing on
 * another. Empty means the system's default. The screen before a meeting starts with them, and a choice made there is kept too.
 */
export interface DevicePrefs { microphone: string; camera: string; speaker: string; noiseSuppression: boolean;
  /** High-fidelity music mode (T-499): no noise suppression or gain control, a higher Opus bitrate. */
  musicMode: boolean;
  /** With music mode: echo cancellation stays on unless turned off (headphones, a controlled room). */
  echoCancellation: boolean;
  /** Spatial audio (T-587): voices from where their tiles are; off until turned on. */
  spatialAudio: boolean;
  /** "set one as your secondary ringer so it rings when a call comes in" (T-773): an output that rings too; empty for none. */
  secondaryRinger: string;
  /** My camera brightened when the room is dark, and softened (T-989); off until turned on. */
  brighten: boolean; soften: boolean;
  /** "Automatically adjust mic sensitivity" (T-1029): the browser levels my volume; on unless turned off. */
  autoGain: boolean;
  /** I last chose to join muted (T-1028), on the screen before a meeting. */
  joinMuted: boolean }

const KEY = "bc.devices";
const DEFAULTS: DevicePrefs = { microphone: "", camera: "", speaker: "", noiseSuppression: true, musicMode: false, echoCancellation: true, spatialAudio: false,
  secondaryRinger: "", brighten: false, soften: false, autoGain: true, joinMuted: false };

export function readDevicePrefs(): DevicePrefs {
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) ?? "{}") as Partial<DevicePrefs>;
    return {
      microphone: typeof saved.microphone === "string" ? saved.microphone : "",
      camera: typeof saved.camera === "string" ? saved.camera : "",
      speaker: typeof saved.speaker === "string" ? saved.speaker : "",
      noiseSuppression: saved.noiseSuppression !== false,
      musicMode: saved.musicMode === true,
      echoCancellation: saved.echoCancellation !== false,
      spatialAudio: saved.spatialAudio === true,
      secondaryRinger: typeof saved.secondaryRinger === "string" ? saved.secondaryRinger : "",
      brighten: saved.brighten === true,
      soften: saved.soften === true,
      autoGain: saved.autoGain !== false,
      joinMuted: saved.joinMuted === true,
    };
  } catch {
    return { ...DEFAULTS };
  }
}

export function saveDevicePrefs(change: Partial<DevicePrefs>): DevicePrefs {
  const next = { ...readDevicePrefs(), ...change };
  localStorage.setItem(KEY, JSON.stringify(next));
  return next;
}

/** Browsers that can play generated sound (the ringtones) on a chosen device (AudioContext.setSinkId), for a secondary ringer (T-773). */
export const canRingElsewhere = typeof AudioContext !== "undefined" && "setSinkId" in AudioContext.prototype;

/** Browsers that can route audio to a chosen device (HTMLMediaElement.setSinkId). */
export const canChooseSpeaker = typeof HTMLMediaElement !== "undefined" && "setSinkId" in HTMLMediaElement.prototype;

/**
 * The microphone as the settings ask (T-499; Microsoft Support "Use high-fidelity music mode to play music in Microsoft Teams", read
 * 2026-12-14: speech filters "can dramatically alter music"; echo cancellation is on by default and can be turned off, noise suppression
 * and gain control are not applied). Speech: the browser's echo cancellation, the chosen gain control and noise suppression.
 */
export function micConstraints(prefs: DevicePrefs, microphone = prefs.microphone): MediaTrackConstraints {
  const music = prefs.musicMode;
  return {
    echoCancellation: music ? prefs.echoCancellation : true,
    noiseSuppression: music ? false : prefs.noiseSuppression,
    autoGainControl: !music && prefs.autoGain,
    ...(music ? { channelCount: { ideal: 2 } } : {}),
    ...(microphone ? { deviceId: { ideal: microphone } } : {}),
  };
}

/** Opus at this average bitrate in music mode (speech uses the browser's default, around 32 kbit/s). */
export const MUSIC_BITRATE = 128_000;

/** Lets my Opus encoder use the music bitrate and stereo: the parameters go on the Opus format lines of the node's answer (RFC 7587). */
export function withMusicBitrate(sdp: string): string {
  const newline = sdp.includes("\r\n") ? "\r\n" : "\n";
  const lines = sdp.split(newline);
  const opus = new Set(lines.map((line) => /^a=rtpmap:(\d+) opus\/48000/i.exec(line)?.[1]).filter((pt): pt is string => !!pt));
  const extra = `maxaveragebitrate=${MUSIC_BITRATE};stereo=1;sprop-stereo=1`;
  const out: string[] = [];
  lines.forEach((line, index) => {
    const fmtp = /^a=fmtp:(\d+) (.*)$/.exec(line);
    if (fmtp && opus.has(fmtp[1]!)) {
      const kept = fmtp[2]!.split(";").map((p) => p.trim()).filter((p) => p && !/^(maxaveragebitrate|stereo|sprop-stereo)=/.test(p));
      out.push(`a=fmtp:${fmtp[1]} ${[...kept, extra].join(";")}`);
      return;
    }
    out.push(line);
    // An Opus format without a format line in its section gets one.
    const rtpmap = /^a=rtpmap:(\d+) opus\/48000/i.exec(line);
    if (rtpmap) {
      let next = index + 1;
      let found = false;
      while (next < lines.length && !lines[next]!.startsWith("m=")) {
        if (lines[next]!.startsWith(`a=fmtp:${rtpmap[1]} `)) found = true;
        next++;
      }
      if (!found) out.push(`a=fmtp:${rtpmap[1]} ${extra}`);
    }
  });
  return out.join(newline);
}
