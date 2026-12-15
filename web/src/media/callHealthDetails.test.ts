import { describe, expect, it } from "vitest";
import { callHealthOf } from "./callHealthDetails";

/** A getStats() report from plain records, as the browser gives them. */
const report = (stats: Record<string, unknown>[]) => new Map(stats.map((s) => [s.id as string, s])) as unknown as RTCStatsReport;

const at = (ms: number, sentAudio: number, sentScreen: number, gotAudio: number, gotLost: number) => report([
  { id: "pair", type: "candidate-pair", nominated: true, currentRoundTripTime: 0.042, availableOutgoingBitrate: 2_500_000 },
  { id: "c-opus", type: "codec", mimeType: "audio/opus" },
  { id: "c-vp8", type: "codec", mimeType: "video/VP8" },
  { id: "src-mic", type: "media-source", kind: "audio", trackIdentifier: "mic" },
  { id: "src-cam", type: "media-source", kind: "video", trackIdentifier: "cam" },
  { id: "src-screen", type: "media-source", kind: "video", trackIdentifier: "my-screen" },
  { id: "out-a", type: "outbound-rtp", kind: "audio", timestamp: ms, bytesSent: sentAudio, packetsSent: 50 * (ms / 1000), codecId: "c-opus", mediaSourceId: "src-mic" },
  { id: "out-cam-lo", type: "outbound-rtp", kind: "video", timestamp: ms, bytesSent: 1000, packetsSent: 10, codecId: "c-vp8", mediaSourceId: "src-cam",
    frameWidth: 320, frameHeight: 180, framesPerSecond: 15 },
  { id: "out-cam-hi", type: "outbound-rtp", kind: "video", timestamp: ms, bytesSent: 1000, packetsSent: 10, codecId: "c-vp8", mediaSourceId: "src-cam",
    frameWidth: 1280, frameHeight: 720, framesPerSecond: 30 },
  { id: "out-screen", type: "outbound-rtp", kind: "video", timestamp: ms, bytesSent: sentScreen, packetsSent: 20, codecId: "c-vp8", mediaSourceId: "src-screen",
    frameWidth: 1920, frameHeight: 1080, framesPerSecond: 5 },
  { id: "in-a", type: "inbound-rtp", kind: "audio", timestamp: ms, bytesReceived: 0, packetsReceived: gotAudio, packetsLost: gotLost, jitter: 0.012, codecId: "c-opus" },
  { id: "in-screen", type: "inbound-rtp", kind: "video", timestamp: ms, bytesReceived: 0, packetsReceived: 0, packetsLost: 0, trackIdentifier: "their-screen",
    frameWidth: 1600, frameHeight: 900, framesPerSecond: 4, codecId: "c-vp8" },
]);

describe("call health (T-699)", () => {
  it("reads network, audio, video and screen sharing, telling a shared screen from the camera", () => {
    const screens = new Set(["my-screen", "their-screen"]);
    const first = callHealthOf(at(10_000, 40_000, 100_000, 500, 0), null, screens);
    expect(first.health.network).toEqual({ rttMs: 42, receivedLossPct: null, sendLimitKbps: 2500 });
    expect(first.health.audio.sent.codec).toBe("opus");
    expect(first.health.audio.sent.kbps).toBeNull();
    expect(first.health.audio.received.jitterMs).toBe(12);
    // The camera's largest simulcast layer; the screen apart from it, sent and received.
    expect(first.health.video.sent).toMatchObject({ width: 1280, height: 720, fps: 30, codec: "VP8" });
    expect(first.health.screen.sent).toMatchObject({ width: 1920, height: 1080, fps: 5 });
    expect(first.health.screen.received).toMatchObject({ width: 1600, height: 900, fps: 4 });
    expect(first.health.video.received.width).toBeNull();

    // 15 s later: 60 kB more audio is 32 kbps; 10 of 760 new audio packets lost is 1.3%.
    const next = callHealthOf(at(25_000, 100_000, 100_000, 1250, 10), first.totals, screens);
    expect(next.health.audio.sent.kbps).toBe(32);
    expect(next.health.screen.sent.kbps).toBe(0);
    expect(next.health.audio.received.lossPct).toBe(1.3);
    expect(next.health.network.receivedLossPct).toBe(1.3);
  });
});
