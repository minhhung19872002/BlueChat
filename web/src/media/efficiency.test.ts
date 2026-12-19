import { afterEach, describe, expect, it } from "vitest";
import { applyEfficiency, efficiencyMode, efficiencyOn, lowResources, setEfficiencyMode } from "./efficiency";
import { videoPlan } from "./callConnection";

afterEach(() => { localStorage.clear(); delete document.documentElement.dataset.efficiency; });

describe("efficiency mode (T-748)", () => {
  it("is on when resources are low by default, always or never as chosen", () => {
    expect(efficiencyMode()).toBe("auto");
    expect(lowResources({ hardwareConcurrency: 2 })).toBe(true);
    expect(lowResources({ hardwareConcurrency: 8, deviceMemory: 2 })).toBe(true);
    expect(lowResources({ hardwareConcurrency: 8, deviceMemory: 8 })).toBe(false);
    expect(efficiencyOn("auto", true)).toBe(true);
    expect(efficiencyOn("never", true)).toBe(false);
    expect(efficiencyOn("always", false)).toBe(true);
  });

  it("lowers the camera and marks the page", () => {
    expect(videoPlan(null, true).camera).toMatchObject({ height: { ideal: 360 }, frameRate: { ideal: 15 } });
    expect(videoPlan(null, false).camera).toMatchObject({ height: { ideal: 720 } });
    setEfficiencyMode("always");
    expect(document.documentElement.dataset.efficiency).toBe("on");
    setEfficiencyMode("never");
    expect(document.documentElement.dataset.efficiency).toBeUndefined();
    applyEfficiency();
    expect(efficiencyMode()).toBe("never");
  });
});
