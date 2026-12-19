import { describe, expect, it } from "vitest";
import { videoPlan } from "./callConnection";

describe("how my camera and screen go out (T-670)", () => {
  it("keeps 720p and the browser's own screen bitrate outside town halls", () => {
    const plan = videoPlan(null);
    expect(plan.camera).toEqual({ width: { ideal: 1280 }, height: { ideal: 720 } });
    expect([plan.cameraBitrate, plan.screenHeight, plan.screenBitrate]).toEqual([1_200_000, null, null]);
  });

  it("caps a town hall's screen at 720p by default", () => {
    const plan = videoPlan({ maxHeight: 720, highBitrate: false });
    expect([plan.cameraBitrate, plan.screenHeight, plan.screenBitrate]).toEqual([1_200_000, 720, null]);
  });

  it("allows 1080p and a higher bitrate where the events policy says so", () => {
    const plan = videoPlan({ maxHeight: 1080, highBitrate: true });
    expect(plan.camera).toEqual({ width: { ideal: 1920 }, height: { ideal: 1080 } });
    expect([plan.cameraBitrate, plan.screenHeight, plan.screenBitrate]).toEqual([4_000_000, 1080, 6_000_000]);
    expect(videoPlan({ maxHeight: 720, highBitrate: true }).cameraBitrate).toBe(2_500_000);
    expect(videoPlan({ maxHeight: 1080, highBitrate: false }).cameraBitrate).toBe(2_500_000);
  });
});

describe("my meeting policy's media bit rate (T-756)", async () => {
  const { capBitrate } = await import("./callConnection");
  it("caps each stream at the policy's rate and leaves it alone without one", () => {
    expect(capBitrate(1_200_000, 800)).toBe(800_000);
    expect(capBitrate(150_000, 800)).toBe(150_000);
    expect(capBitrate(undefined, 800)).toBe(800_000);
    expect(capBitrate(1_200_000, null)).toBe(1_200_000);
    expect(capBitrate(undefined, null)).toBeUndefined();
  });
});
