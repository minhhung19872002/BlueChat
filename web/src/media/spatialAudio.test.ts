import { describe, expect, it } from "vitest";
import { panFor, spatialApplies } from "./spatialAudio";

describe("spatial audio (T-587)", () => {
  it("pans a voice by where its tile sits across the gallery, never fully into one ear", () => {
    const area = { left: 100, width: 900 };
    expect(panFor({ left: 100, width: 300 }, area)).toBeCloseTo(-0.8 * (2 / 3), 5);
    expect(panFor({ left: 400, width: 300 }, area)).toBeCloseTo(0, 5);
    expect(panFor({ left: 700, width: 300 }, area)).toBeCloseTo(0.8 * (2 / 3), 5);
    expect(panFor({ left: 0, width: 0 }, area)).toBe(-0.8);
    expect(panFor({ left: 5, width: 5 }, { left: 0, width: 0 })).toBe(0);
  });

  it("applies with more than two people and at most 100, in the gallery, out of music mode", () => {
    expect(spatialApplies(true, 3, true, false)).toBe(true);
    expect(spatialApplies(true, 2, true, false)).toBe(false);
    expect(spatialApplies(true, 101, true, false)).toBe(false);
    expect(spatialApplies(true, 3, false, false)).toBe(false);
    expect(spatialApplies(true, 3, true, true)).toBe(false);
    expect(spatialApplies(false, 3, true, false)).toBe(false);
  });
});
