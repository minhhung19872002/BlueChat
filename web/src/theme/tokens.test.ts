import { describe, expect, it } from "vitest";
import { palettes, textPairs, uiPairs } from "./tokens";

// WCAG 2.1 relative luminance and contrast ratio, computed - not eyeballed (spec §7.1, lesson 11).
function luminance(hex: string): number {
  const n = parseInt(hex.slice(1), 16);
  const channels = [(n >> 16) & 255, (n >> 8) & 255, n & 255].map((c) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * channels[0]! + 0.7152 * channels[1]! + 0.0722 * channels[2]!;
}

export function contrast(a: string, b: string): number {
  const [l1, l2] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (l1 + 0.05) / (l2 + 0.05);
}

describe("theme contrast", () => {
  for (const name of ["light", "dark", "contrast"] as const) {
    for (const [fg, bg] of textPairs) {
      it(`${name}: ${fg} on ${bg} >= 4.5:1`, () => {
        expect(contrast(palettes[name][fg], palettes[name][bg])).toBeGreaterThanOrEqual(4.5);
      });
    }
    for (const [fg, bg] of uiPairs) {
      it(`${name}: ${fg} against ${bg} >= 3:1`, () => {
        expect(contrast(palettes[name][fg], palettes[name][bg])).toBeGreaterThanOrEqual(3);
      });
    }
  }

  it("high contrast text reaches 7:1 (WCAG AAA) on its backgrounds", () => {
    const p = palettes.contrast;
    expect(contrast(p.text, p.bg)).toBeGreaterThanOrEqual(7);
    expect(contrast(p.onPrimary, p.primary)).toBeGreaterThanOrEqual(7);
  });
});
