import { afterEach, describe, expect, it, vi } from "vitest";
import { RINGTONES, startRing } from "./ringtone";

class FakeContext {
  static made: FakeContext[] = [];
  currentTime = 0;
  destination = {};
  oscillators: { frequency: { value: number } }[] = [];
  closed = false;
  constructor() { FakeContext.made.push(this); }
  createOscillator() {
    const oscillator = { frequency: { value: 0 }, connect: (node: unknown) => node, start: vi.fn(), stop: vi.fn() };
    this.oscillators.push(oscillator);
    return oscillator;
  }
  createGain() {
    return { gain: { setValueAtTime: vi.fn(), exponentialRampToValueAtTime: vi.fn() }, connect: (node: unknown) => node };
  }
  close() { this.closed = true; return Promise.resolve(); }
}

afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); FakeContext.made = []; });

describe("ringtones (T-357)", () => {
  it("offers the same rings the server accepts", () => {
    expect(Object.keys(RINGTONES)).toEqual(["classic", "rise", "pulse", "soft"]);
  });

  it("rings the secondary ringer too, not for a preview (T-773)", () => {
    const sinks: string[] = [];
    class SinkContext extends FakeContext { setSinkId(id: string) { sinks.push(id); return Promise.resolve(); } }
    vi.stubGlobal("AudioContext", SinkContext);
    const stop = startRing("classic", false, "headset-2");
    expect(FakeContext.made).toHaveLength(2);
    expect(sinks).toEqual(["headset-2"]);
    expect(FakeContext.made[1]!.oscillators.map((o) => o.frequency.value)).toEqual([660, 880]);
    stop();
    expect(FakeContext.made.every((c) => c.closed)).toBe(true);
    FakeContext.made = [];
    startRing("classic", true)();
    expect(FakeContext.made).toHaveLength(1);
  });

  it("plays the chosen ring, repeats it until stopped, and plays a preview once", () => {
    vi.useFakeTimers();
    vi.stubGlobal("AudioContext", FakeContext);
    const stop = startRing("rise");
    const context = FakeContext.made[0]!;
    expect(context.oscillators.map((o) => o.frequency.value)).toEqual([523, 659, 784, 1047]);
    vi.advanceTimersByTime(RINGTONES.rise.every);
    expect(context.oscillators).toHaveLength(8);
    stop();
    expect(context.closed).toBe(true);
    vi.advanceTimersByTime(RINGTONES.rise.every * 3);
    expect(context.oscillators).toHaveLength(8);

    startRing("pulse", true);
    vi.advanceTimersByTime(RINGTONES.pulse.every * 3);
    expect(FakeContext.made[1]!.oscillators).toHaveLength(3);
  });
});
