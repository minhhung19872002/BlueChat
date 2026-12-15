import { describe, expect, it } from "vitest";
import { encodeQr, qrCapacity, QR_MAX_VERSION } from "./qrEncode";
import fixtures from "./qrEncode.fixtures.json";

const rows = (matrix: boolean[][]) => matrix.map((row) => row.map((dark) => (dark ? "1" : "0")).join(""));

describe("QR code encoder (T-644)", () => {
  it("draws the same symbol as the independent Python qrcode package for every mask, versions 1 to 10", () => {
    // tests/qr/make-fixtures.py
    expect(fixtures.length).toBe(40);
    for (const fixture of fixtures) {
      const matrix = encodeQr(fixture.text, fixture.mask);
      expect(matrix.length, `${fixture.text} v${fixture.version}`).toBe(fixture.version * 4 + 17);
      expect(rows(matrix), `${fixture.text} mask ${fixture.mask}`).toEqual(fixture.rows);
    }
  });

  it("picks one of the eight masks by itself and refuses text longer than version 10 holds", () => {
    const text = fixtures[8]!.text;
    const chosen = rows(encodeQr(text));
    expect(fixtures.filter((fixture) => fixture.text === text).some((fixture) => fixture.rows.join() === chosen.join())).toBe(true);
    expect(qrCapacity(QR_MAX_VERSION)).toBe(213);
    expect(() => encodeQr("z".repeat(214))).toThrow(RangeError);
    expect(encodeQr("z".repeat(213)).length).toBe(57);
  });
});
