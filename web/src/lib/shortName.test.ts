import { describe, expect, it } from "vitest";
import { shortName } from "./shortName";

describe("short name", () => {
  it("is the given name, which comes last in Vietnamese (BUG-185)", () => {
    expect(["Dương Mỹ Duyên", "Lê Hoàng Anh", "Trần An", "Nguyen Thi Lan", "Ann Lee", "John van Dyk", "Ann", " "].map(shortName))
      .toEqual(["Duyên", "Anh", "An", "Lan", "Ann", "John", "Ann", ""]);
  });
});
