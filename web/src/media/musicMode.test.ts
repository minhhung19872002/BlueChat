import { describe, expect, it } from "vitest";
import { MUSIC_BITRATE, micConstraints, withMusicBitrate, type DevicePrefs } from "./devicePrefs";

const prefs: DevicePrefs = { microphone: "", camera: "", speaker: "", noiseSuppression: true, musicMode: false, echoCancellation: true, spatialAudio: false, secondaryRinger: "", brighten: false, soften: false, autoGain: true, joinMuted: false };

describe("high-fidelity music mode (T-499)", () => {
  it("drops the speech filters, keeping echo cancellation unless turned off", () => {
    expect(micConstraints(prefs)).toEqual({ echoCancellation: true, noiseSuppression: true, autoGainControl: true });
    expect(micConstraints({ ...prefs, noiseSuppression: false }, "mic-2")).toEqual({ echoCancellation: true, noiseSuppression: false,
      autoGainControl: true, deviceId: { ideal: "mic-2" } });
    expect(micConstraints({ ...prefs, autoGain: false }).autoGainControl).toBe(false); // T-1029
    const music = { ...prefs, musicMode: true };
    expect(micConstraints(music)).toEqual({ echoCancellation: true, noiseSuppression: false, autoGainControl: false, channelCount: { ideal: 2 } });
    expect(micConstraints({ ...music, echoCancellation: false }).echoCancellation).toBe(false);
  });

  it("lets Opus use the music bitrate in every audio section of the answer, and leaves the rest alone", () => {
    const answer = ["v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0",
      "m=audio 9 UDP/TLS/RTP/SAVPF 111", "a=mid:0", "a=rtpmap:111 opus/48000/2", "a=fmtp:111 minptime=10;useinbandfec=1;stereo=0",
      "m=audio 9 UDP/TLS/RTP/SAVPF 111", "a=mid:1", "a=rtpmap:111 opus/48000/2",
      "m=video 9 UDP/TLS/RTP/SAVPF 96", "a=mid:2", "a=rtpmap:96 VP8/90000", "a=fmtp:96 max-fr=30", ""].join("\r\n");
    const out = withMusicBitrate(answer);
    const lines = out.split("\r\n");
    const extra = `maxaveragebitrate=${MUSIC_BITRATE};stereo=1;sprop-stereo=1`;
    expect(lines).toContain(`a=fmtp:111 minptime=10;useinbandfec=1;${extra}`);
    // The section without a format line gets one, right after its rtpmap.
    expect(lines[lines.indexOf("a=mid:1") + 2]).toBe(`a=fmtp:111 ${extra}`);
    expect(lines).toContain("a=fmtp:96 max-fr=30");
    expect(out.endsWith("\r\n")).toBe(true);
    expect(out.includes("\r\r")).toBe(false);
    expect(withMusicBitrate(out)).toBe(out);
  });
});
