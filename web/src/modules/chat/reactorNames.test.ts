import { describe, expect, it } from "vitest";
import { reactorNames } from "./ChatMessageItem";

describe("who reacted (T-425)", () => {
  it("names everyone up to ten, then says how many more", () => {
    const more = (count: number) => `and ${count} more`;
    expect(reactorNames(undefined, more)).toBeUndefined();
    expect(reactorNames(["You", "Ana"], more)).toBe("You, Ana");
    const many = Array.from({ length: 13 }, (_, i) => `P${i + 1}`);
    expect(reactorNames(many, more)).toBe("P1, P2, P3, P4, P5, P6, P7, P8, P9, P10 and 3 more");
  });
});
