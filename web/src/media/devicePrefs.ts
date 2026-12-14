/**
 * The devices chosen in Settings > Devices (T-468), kept on this device: a microphone, camera or speaker of one computer means nothing on
 * another. Empty means the system's default. The screen before a meeting starts with them, and a choice made there is kept too.
 */
export interface DevicePrefs { microphone: string; camera: string; speaker: string; noiseSuppression: boolean }

const KEY = "bc.devices";
const DEFAULTS: DevicePrefs = { microphone: "", camera: "", speaker: "", noiseSuppression: true };

export function readDevicePrefs(): DevicePrefs {
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) ?? "{}") as Partial<DevicePrefs>;
    return {
      microphone: typeof saved.microphone === "string" ? saved.microphone : "",
      camera: typeof saved.camera === "string" ? saved.camera : "",
      speaker: typeof saved.speaker === "string" ? saved.speaker : "",
      noiseSuppression: saved.noiseSuppression !== false,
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

/** Browsers that can route audio to a chosen device (HTMLMediaElement.setSinkId). */
export const canChooseSpeaker = typeof HTMLMediaElement !== "undefined" && "setSinkId" in HTMLMediaElement.prototype;
