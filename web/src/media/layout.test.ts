import { describe, expect, it } from "vitest";
import { arrange, largeTiles, type ArrangeInput } from "./layout";

const base: ArrangeInput = {
  participants: ["a", "b", "c", "d", "e", "f"], sharing: [], speaker: null, spotlights: [], pinned: null, hideCameraOff: false,
  cameraOff: new Set(), layout: "grid", page: 0, slots: 4,
};

describe("meeting layouts", () => {
  it("pages the grid by the slots there are, and keeps the page in range", () => {
    expect(arrange(base)).toMatchObject({ tiles: ["a", "b", "c", "d"], page: 0, pages: 2, layers: [1, 1, 1, 1] });
    expect(arrange({ ...base, page: 1 })).toMatchObject({ tiles: ["e", "f"], page: 1, pages: 2 });
    expect(arrange({ ...base, page: 9 }).page).toBe(1);
    expect(arrange({ ...base, participants: ["a"] }).layers).toEqual([2]);
  });

  it("asks for the half layer when a big page has wide tiles, and only then (T-978)", () => {
    const nine = { ...base, participants: Array.from({ length: 9 }, (_, i) => `p${i}`), slots: 10, perPage: 9 };
    expect(new Set(arrange({ ...nine, width: 1920 }).layers)).toEqual(new Set([1]));
    expect(new Set(arrange({ ...nine, width: 1366 }).layers)).toEqual(new Set([0]));
    expect(arrange({ ...nine, width: 1920, sharing: ["p0"] }).layers.slice(1).every((layer) => layer === 0)).toBe(true);
  });

  it("keeps my signers on the stage on every page, at the full layer, in every layout (T-498)", () => {
    const signing = { ...base, signers: ["e", "f"] };
    expect(arrange(signing)).toMatchObject({ tiles: ["e", "f", "a", "b"], pages: 2, layers: [2, 2, 1, 1] });
    expect(arrange({ ...signing, page: 1 }).tiles).toEqual(["e", "f", "c", "d"]);
    // After the organiser's spotlight; with a shared screen they still come before the others in the strip.
    expect(arrange({ ...signing, spotlights: ["c"] }).tiles.slice(0, 3)).toEqual(["c", "e", "f"]);
    expect(arrange({ ...signing, layout: "content", sharing: ["a"] })).toMatchObject({ tiles: ["e", "f", "a"], layers: [2, 2, 2, 0] });
    expect(arrange({ ...signing, layout: "speaker", speaker: "b" })).toMatchObject({ big: "e", layers: [2, 2, 0, 0] });
    // Shown even when people with their camera off are hidden.
    expect(arrange({ ...signing, hideCameraOff: true, cameraOff: new Set(["f"]) }).tiles).toContain("f");
  });

  it("puts the spotlight before my pin and both before everyone else", () => {
    expect(arrange({ ...base, spotlights: ["e"], pinned: "f" }).tiles).toEqual(["e", "f", "a", "b"]);
    expect(arrange({ ...base, spotlights: ["x"], pinned: "c" }).tiles).toEqual(["c", "a", "b", "d"]);
  });

  it("puts people with video first when asked, after the spotlight and my pin, keeping their order (T-376)", () => {
    const off = new Set(["a", "c"]);
    expect(arrange({ ...base, cameraOff: off }).tiles).toEqual(["a", "b", "c", "d"]);
    expect(arrange({ ...base, cameraOff: off, videoFirst: true }).tiles).toEqual(["b", "d", "e", "f"]);
    expect(arrange({ ...base, cameraOff: off, videoFirst: true, pinned: "c" }).tiles).toEqual(["c", "b", "d", "e"]);
    expect(arrange({ ...base, cameraOff: off, videoFirst: true, page: 1 }).tiles).toEqual(["a", "c"]);
  });

  it("gives the speaker layout one large tile at full size: spotlight, then pin, then who is speaking", () => {
    expect(arrange({ ...base, layout: "speaker", speaker: "c" })).toMatchObject({ big: "c", tiles: ["c", "a", "b", "d"], layers: [2, 0, 0, 0] });
    expect(arrange({ ...base, layout: "speaker", speaker: "c", pinned: "f" }).big).toBe("f");
    expect(arrange({ ...base, layout: "speaker", speaker: "c", pinned: "f", spotlights: ["b"] }).big).toBe("b");
  });

  it("shows a shared screen in a slot of its own, large in the content layout with a small strip", () => {
    expect(arrange({ ...base, sharing: ["b"] })).toMatchObject({ screen: "b", tiles: ["a", "b", "c"], layers: [2, 0, 0, 0] });
    expect(arrange({ ...base, sharing: ["b"], layout: "content" })).toMatchObject({ screen: "b", tiles: ["a", "b", "c"], layers: [2, 0, 0, 0] });
    expect(arrange({ ...base, layout: "content" }).screen).toBeNull();
    // Two people share (T-959): both screens at the full layer, a slot less for people, no video beside the content; a third waits.
    expect(arrange({ ...base, sharing: ["b", "c", "d"], beside: true })).toMatchObject({ screen: "b", screens: ["b", "c"], beside: null, tiles: ["a", "b"],
      layers: [2, 2, 0, 0] });
    expect(arrange({ ...base, sharing: ["b", "c"], layout: "content" }).layers.slice(0, 2)).toEqual([2, 2]);
    // The person sharing beside their content (T-503): kept, at the full layer, even with "Content only"; nobody else gains.
    expect(arrange({ ...base, sharing: ["c"], layout: "content", beside: true })).toMatchObject({ screen: "c", beside: "c", tiles: ["c", "a", "b"],
      layers: [2, 2, 0, 0] });
    expect(arrange({ ...base, sharing: ["c"], layout: "content", contentOnly: true, beside: true })).toMatchObject({ tiles: ["c"], layers: [2, 2] });
    expect(arrange({ ...base, sharing: ["c"], layout: "content" }).beside).toBeNull();
    // A town hall's "Content only" (T-502): the shared screen and nobody else.
    expect(arrange({ ...base, sharing: ["b"], layout: "content", contentOnly: true })).toMatchObject({ screen: "b", tiles: [], layers: [2] });
  });

  it("gives everyone in the spotlight a large tile, first come first (T-1024)", () => {
    const two = arrange({ ...base, layout: "speaker", speaker: "a", spotlights: ["e", "c"], pinned: "b" });
    expect(two).toMatchObject({ big: "e", bigs: ["e", "c"], tiles: ["e", "c", "b", "a"], layers: [2, 2, 0, 0] });
    // Three and more share the large area: the half layer is enough.
    expect(arrange({ ...base, layout: "speaker", spotlights: ["e", "c", "f"] })).toMatchObject({ bigs: ["e", "c", "f"], layers: [1, 1, 1, 0] });
    // Someone in the spotlight who is not among the others (me) takes no tile.
    expect(arrange({ ...base, layout: "speaker", spotlights: ["me", "c"] })).toMatchObject({ big: "c", bigs: ["c"] });
    expect(arrange({ ...base, spotlights: ["e", "c"] })).toMatchObject({ bigs: [], tiles: ["e", "c", "a", "b"] });
    expect(arrange({ ...base, hideCameraOff: true, cameraOff: new Set(["a", "c", "e"]), spotlights: ["e", "c"] }).tiles).toEqual(["e", "c", "b", "d"]);
  });

  it("shares the large area between two to seven people (T-1024)", () => {
    expect([1, 2, 3, 4, 5, 6, 7].map((n) => largeTiles(n)).map((l) => [l.across, l.rows, l.acrossTall, l.rowsTall])).toEqual([
      [1, 1, 1, 1], [2, 1, 1, 2], [3, 1, 1, 3], [2, 2, 2, 2], [3, 2, 2, 3], [3, 2, 2, 3], [4, 2, 2, 4]]);
  });

  it("hides people with the camera off when asked, except the spotlight and my pin", () => {
    const cameraOff = new Set(["a", "b", "c"]);
    expect(arrange({ ...base, hideCameraOff: true, cameraOff }).tiles).toEqual(["d", "e", "f"]);
    expect(arrange({ ...base, hideCameraOff: true, cameraOff, pinned: "b" }).tiles).toEqual(["b", "d", "e", "f"]);
  });
});
