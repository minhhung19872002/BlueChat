import { describe, expect, it } from "vitest";
import { gridColumns, pageSizeFor, readMaxGridSize, slotsNeeded, type GridInput } from "./gridSize";

const laptop = { width: 1366, height: 768 };
const base: GridInput = { max: "auto", space: laptop, people: 30, large: true, alone: true, modest: false };

describe("how many people a page shows (T-978)", () => {
  it("follows the window", () => {
    const at = (width: number, height: number) => pageSizeFor({ ...base, people: 60, space: { width, height } });
    expect([at(375, 812), at(812, 375), at(768, 1024), at(1366, 768), at(1920, 1080)]).toEqual([4, 4, 9, 16, 49]);
    expect(pageSizeFor({ ...base, people: 60, space: { width: 1920, height: 1080 }, large: false })).toBe(16);
  });

  it("is no larger than the people there are", () => {
    expect([1, 4, 5, 9, 10, 40].map((people) => pageSizeFor({ ...base, people }))).toEqual([4, 4, 9, 9, 16, 16]);
  });

  it("stays at four beside shared content, in other layouts and on a device to be spared", () => {
    expect(pageSizeFor({ ...base, alone: false })).toBe(4);
    expect(pageSizeFor({ ...base, modest: true })).toBe(4);
  });

  it("takes a choice as a maximum the window may lower", () => {
    expect(pageSizeFor({ ...base, max: 9 })).toBe(9);
    expect(pageSizeFor({ ...base, max: 4 })).toBe(4);
    expect(pageSizeFor({ ...base, max: 49 })).toBe(49);
    expect(pageSizeFor({ ...base, max: 49, large: false })).toBe(16);
    expect(pageSizeFor({ ...base, max: 16, space: { width: 375, height: 812 } })).toBe(4);
    expect(pageSizeFor({ ...base, max: 16, alone: false })).toBe(16); // chosen: also under a shared screen (T-375)
  });

  it("opens slots for cameras only, in steps, with one more for a shared screen", () => {
    expect([0, 4, 5, 9, 10, 16, 30].map((cameras) => slotsNeeded("auto", 16, cameras))).toEqual([4, 4, 10, 10, 17, 17, 17]);
    expect(slotsNeeded("auto", 49, 49)).toBe(50);
    expect(slotsNeeded("auto", 4, 30)).toBe(4);
    expect(slotsNeeded(16, 16, 1)).toBe(17);
  });

  it("reads a kept choice and lays out the columns", () => {
    expect([null, "4", "49", "7", "auto"].map(readMaxGridSize)).toEqual(["auto", 4, 49, "auto", "auto"]);
    expect([5, 9, 10, 16, 17, 25, 36, 49].map(gridColumns)).toEqual([3, 3, 4, 4, 5, 5, 6, 7]);
  });
});
