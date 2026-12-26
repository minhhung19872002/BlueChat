/**
 * Opening the microphone and camera without either being needed to join (BUG-335; Microsoft Support "Manage audio settings in Microsoft
 * Teams meetings", read 2026-12-26: "Don't use audio" — "You'll join the meeting muted."). A device that does not open leaves the
 * other one working, and says why.
 */
export type DeviceTrouble = "refused" | "missing" | "busy";

export function troubleOf(failure: unknown): DeviceTrouble {
  const name = (failure as { name?: string } | null)?.name;
  if (name === "NotAllowedError" || name === "SecurityError") return "refused";
  if (name === "NotFoundError" || name === "OverconstrainedError") return "missing";
  return "busy";
}

/** Closes what was opened before joining that this meeting does not let me send. */
export function dropDevices(media: MediaStream, kind: "audio" | "video"): void {
  for (const track of kind === "audio" ? [...media.getAudioTracks()] : [...media.getVideoTracks()]) { track.stop(); media.removeTrack(track); }
}

export interface OpenedDevices { media: MediaStream; mic: DeviceTrouble | null; camera: DeviceTrouble | null }

async function openOne(asked: MediaStreamConstraints): Promise<MediaStream | DeviceTrouble> {
  // A page that is not served securely has no devices at all.
  const devices = navigator.mediaDevices as MediaDevices | undefined;
  if (!devices?.getUserMedia) return "missing";
  return devices.getUserMedia(asked).catch(troubleOf);
}

/** Opens what is asked for (false: not asked for), together so the browser asks once, else each by itself. Never fails. */
export async function openDevices(audio: MediaTrackConstraints | false, video: MediaTrackConstraints | false): Promise<OpenedDevices> {
  if (audio && video) {
    const both = await openOne({ audio, video });
    if (typeof both !== "string") return { media: both, mic: null, camera: null };
  }
  const heard = audio ? await openOne({ audio }) : null;
  const seen = video ? await openOne({ video }) : null;
  const streams = [heard, seen].filter((one): one is MediaStream => one !== null && typeof one !== "string");
  const media = streams[0] ?? new MediaStream();
  streams[1]?.getTracks().forEach((track) => media.addTrack(track));
  return { media, mic: typeof heard === "string" ? heard : null, camera: typeof seen === "string" ? seen : null };
}
