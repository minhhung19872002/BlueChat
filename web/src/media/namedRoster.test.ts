import { describe, expect, it } from "vitest";
import { namedRoster } from "./callConnection";

describe("the roster's names", () => {
  it("leave me out and show an attendee whose name is hidden as one (T-507)", () => {
    expect(namedRoster([{ id: "me", name: "Me" }, { id: "a", name: "An" }, { id: "b", name: "" }], "me", "Attendee"))
      .toEqual([{ id: "a", name: "An" }, { id: "b", name: "Attendee", nameHidden: true }]);
  });
});
