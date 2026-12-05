import { describe, expect, it } from "vitest";
import { MutedSpeechDetector, qualityOf, sampleOf } from "./callHealth";

function report(stats: Record<string, unknown>[]): RTCStatsReport {
  return { forEach: (fn: (s: Record<string, unknown>) => void) => stats.forEach(fn) } as unknown as RTCStatsReport;
}

describe("call health", () => {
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
