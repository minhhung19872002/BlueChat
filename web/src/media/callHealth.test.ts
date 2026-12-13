import { describe, expect, it } from "vitest";
import { MutedSpeechDetector, QualityWindow, networkOf, qualityOf, sampleOf, streamOf } from "./callHealth";

function report(stats: Record<string, unknown>[]): RTCStatsReport {
  return { forEach: (fn: (s: Record<string, unknown>) => void) => stats.forEach(fn) } as unknown as RTCStatsReport;
}

describe("call health", () => {
  it("names the kind of network from the local candidate, else from the Network Information API", () => {
    expect(networkOf("ethernet", undefined)).toBe("wired");
    expect(networkOf("wifi", "cellular")).toBe("wifi");
    expect(networkOf("unknown", "cellular")).toBe("mobile");
    expect(networkOf("vpn", undefined)).toBe("vpn");
    expect(networkOf(undefined, "bluetooth")).toBeNull();
    expect(networkOf(undefined, undefined)).toBeNull();
    expect(streamOf(report([{ type: "candidate-pair", nominated: true, localCandidateId: "L" },
      { type: "local-candidate", id: "L", candidateType: "host", protocol: "udp", networkType: "wifi" }])).network).toBe("wifi");
  });

  it("rates the connection by round trip and loss, the worst measure deciding", () => {
    expect(qualityOf({ rtt: 0.05, upLoss: 0, downLoss: 0.01 })).toBe("good");
    expect(qualityOf({ rtt: 0.25, upLoss: 0, downLoss: 0 })).toBe("fair");
    expect(qualityOf({ rtt: 0.05, upLoss: 0.05, downLoss: null })).toBe("fair");
    expect(qualityOf({ rtt: 0.05, upLoss: null, downLoss: 0.12 })).toBe("poor");
    expect(qualityOf({ rtt: 0.6, upLoss: null, downLoss: null })).toBe("poor");
    expect(qualityOf({ rtt: null, upLoss: null, downLoss: null })).toBeNull();
  });

  it("reads round trip, upstream loss and the downstream loss since the last sample from getStats", () => {
    const first = sampleOf(report([
      { type: "candidate-pair", nominated: true, currentRoundTripTime: 0.08 },
      { type: "candidate-pair", nominated: false, currentRoundTripTime: 0.9 },
      { type: "remote-inbound-rtp", fractionLost: 0.02 },
      { type: "inbound-rtp", packetsReceived: 1000, packetsLost: 10 },
    ]), null);
    expect(first.sample).toEqual({ rtt: 0.08, upLoss: 0.02, downLoss: null });
    const second = sampleOf(report([{ type: "inbound-rtp", packetsReceived: 1090, packetsLost: 20 }]), first.totals);
    expect(second.sample.downLoss).toBeCloseTo(0.1);
  });

  it("waits longer before counting speech when told to: the hand detector (T-378)", () => {
    const d = new MutedSpeechDetector(1500);
    expect(d.feed(0.1, true, 0)).toBe(false);
    expect(d.feed(0.1, true, 1000)).toBe(false);
    expect(d.feed(0.1, true, 1600)).toBe(true);
    expect(d.feed(0.1, false, 1700)).toBe(false);
  });

  it("says I am talking while muted after a moment of speech, and stops when I unmute or go quiet", () => {
    const d = new MutedSpeechDetector();
    expect(d.feed(0.2, true, 0)).toBe(false);
    expect(d.feed(0.2, true, 300)).toBe(false);
    expect(d.feed(0.2, true, 700)).toBe(true);
    expect(d.feed(0.001, true, 1000)).toBe(true);
    expect(d.feed(0.001, true, 3100)).toBe(false);
    expect(d.feed(0.2, true, 3200)).toBe(false);
    expect(d.feed(0.2, true, 4000)).toBe(true);
    expect(d.feed(0.2, false, 4100)).toBe(false);
    expect(d.feed(0.001, false, 4200)).toBe(false);
  });
});

describe("call quality report (T-242)", () => {
  const report = (stats: Record<string, unknown>[]) => ({ forEach: (f: (s: Record<string, unknown>) => void) => stats.forEach(f) }) as unknown as RTCStatsReport;

  it("reads audio jitter and packets, and the selected pair's connection", () => {
    expect(streamOf(report([
      { type: "inbound-rtp", kind: "audio", jitter: 0.012, packetsReceived: 900 },
      { type: "inbound-rtp", kind: "video", jitter: 0.5, packetsReceived: 3000, packetsLost: 30, framesReceived: 600, framesDropped: 6, freezeCount: 2,
        totalFreezesDuration: 1.25 },
      { type: "inbound-rtp", kind: "video", packetsReceived: 1000, packetsLost: -2, framesReceived: 100, framesDropped: 4, freezeCount: 1, totalFreezesDuration: 0.5 },
      { type: "candidate-pair", nominated: true, localCandidateId: "L2" },
      { type: "local-candidate", id: "L1", candidateType: "host", protocol: "udp" },
      { type: "local-candidate", id: "L2", candidateType: "host", protocol: "tcp" },
    ]))).toEqual({ jitter: 0.012, audioPackets: 900, connection: "tcp", network: null,
      video: { packets: 4000, lost: 30, frames: 700, dropped: 10, freezes: 3, freezeSeconds: 1.75 } });
    // A browser without frame counts: packets only.
    expect(streamOf(report([{ type: "inbound-rtp", kind: "video", packetsReceived: 10 }])).video).toEqual({ packets: 10, lost: 0, frames: null, dropped: null, freezes: null,
      freezeSeconds: null });
    expect(streamOf(report([{ type: "candidate-pair", nominated: true, localCandidateId: "R" }, { type: "local-candidate", id: "R", candidateType: "relay", protocol: "udp" }]))
      .connection).toBe("relay");
  });

  it("sums a minute of samples, then starts again; the rest is flushed when the call ends", () => {
    const window = new QualityWindow();
    const t0 = new Date("2026-12-06T08:00:00Z");
    let summary = null;
    for (let i = 0; i < QualityWindow.Length; i++) {
      summary = window.feed({ rtt: i % 2 ? 0.1 : 0.3, upLoss: 0.02, downLoss: null }, { jitter: 0.02, audioPackets: 1000 + i * 50, connection: "udp" },
        new Date(t0.getTime() + i * 2000));
      if (i < QualityWindow.Length - 1) expect(summary).toBeNull();
    }
    expect(summary).toMatchObject({ from: "2026-12-06T08:00:00.000Z", audioPackets: 1450, rttMsAvg: 200, rttMsMax: 300, lossUpAvg: expect.closeTo(0.02, 9), lossDownAvg: null,
      jitterMsAvg: 20, connection: "udp" });
    window.feed({ rtt: 0.05, upLoss: null, downLoss: 0.5 }, { jitter: null, audioPackets: 2500, connection: null }, new Date(t0.getTime() + 62_000));
    expect(window.flush(new Date(t0.getTime() + 63_000))).toMatchObject({ audioPackets: 50, rttMsAvg: 50, lossDownAvg: 0.5, connection: "udp" });
    expect(window.flush(new Date())).toBeNull();
  });

  it("gives the window's received video: packets, frames not shown and packets lost", () => {
    const window = new QualityWindow();
    const t0 = new Date("2026-12-06T08:00:00Z");
    const stream = (packets: number, lost: number, frames: number, dropped: number, freezes: number | null = null, freezeSeconds: number | null = null) =>
      ({ jitter: null, audioPackets: 0, connection: "udp" as const, video: { packets, lost, frames, dropped, freezes, freezeSeconds } });
    window.feed({ rtt: null, upLoss: null, downLoss: null }, stream(1000, 10, 300, 3, 1, 0.4), t0);
    window.feed({ rtt: null, upLoss: null, downLoss: null }, stream(1900, 110, 400, 63, 3, 1.9), new Date(t0.getTime() + 2000));
    expect(window.flush(new Date(t0.getTime() + 4000))).toMatchObject({ videoPackets: 900, videoFrameLossAvg: 0.6, videoLossAvg: 0.1, videoFreezes: 2,
      videoFreezeMs: 1500 });
    // No video at all: nothing to judge.
    window.feed({ rtt: 0.1, upLoss: null, downLoss: null }, { jitter: null, audioPackets: 10, connection: "udp" }, t0);
    expect(window.flush(new Date(t0.getTime() + 2000))).toMatchObject({ videoPackets: 0, videoFrameLossAvg: null, videoLossAvg: null, videoFreezes: 0 });
  });
});
