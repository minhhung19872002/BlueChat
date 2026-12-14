import { describe, expect, it } from "vitest";
import { trimBounds } from "./clipTrim";

describe("trim points (T-465)", () => {
  it("keeps them inside the clip and at least half a second apart", () => {
    expect(trimBounds(1, 4, 10)).toEqual({ from: 1, to: 4 });
    expect(trimBounds(-2, 30, 10)).toEqual({ from: 0, to: 10 });
    expect(trimBounds(5, 5.2, 10)).toBeNull();
    expect(trimBounds(6, 3, 10)).toBeNull();
  });
});
