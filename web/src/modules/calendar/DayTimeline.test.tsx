import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
// jsdom has no DragEvent: a mouse event carries clientY the same way.
if (!("DragEvent" in window)) Object.defineProperty(window, "DragEvent", { value: class extends MouseEvent {}, configurable: true });
afterEach(() => cleanup());
const { DayTimeline, lanes } = await import("./DayTimeline");

const meeting = (id: string, title: string, startAt: string, endAt: string) => ({ id, title, startAt, endAt, cancelled: false } as unknown as Meeting);

describe("meetings at the same time (T-957)", () => {
  it("stand side by side, each group as wide as it needs", () => {
    const spans = lanes([{ id: "a", start: 60, end: 120 }, { id: "b", start: 90, end: 150 }, { id: "c", start: 120, end: 180 }, { id: "d", start: 200, end: 230 }]);
    expect(spans.map((s) => [s.id, s.lane, s.of])).toEqual([["a", 0, 2], ["b", 1, 2], ["c", 0, 2], ["d", 0, 1]]);
  });
});

describe("day timeline: drag a meeting to a new time (T-796)", () => {
  it("drops a meeting I may move on the step of the scale it lands on, keeping where it was grabbed", () => {
    const onMove = vi.fn();
    const mine = meeting("m1", "Plan", "2027-03-01T09:00:00Z", "2027-03-01T09:30:00Z");
    const theirs = meeting("m2", "Their sync", "2027-03-01T11:00:00Z", "2027-03-01T12:00:00Z");
    render(<DayTimeline meetingsOn={() => [mine, theirs]} days={[new Date("2027-03-01T00:00:00Z")]} timeZone="UTC" scale={30}
      canMove={(m) => m.id === "m1"} onMove={onMove} />);
    const plan = screen.getByText("Plan").parentElement!;
    expect(plan.getAttribute("draggable")).toBe("true");
    expect(screen.getByText("Their sync").parentElement!.getAttribute("draggable")).toBeNull();
    // 30-minute rows of 24 px: 0.8 px a minute. Grabbed 8 px below its top, dropped 488 px further down: 10:00 + 10 min → 10:00.
    fireEvent.dragStart(plan, { clientY: 8 });
    fireEvent.drop(plan.parentElement!, { clientY: 8 + 0.8 * 610 });
    expect(onMove).toHaveBeenCalledWith(mine, 600, new Date("2027-03-01T00:00:00Z"));
    // Something else dropped (a file, another tab's text) moves nothing.
    onMove.mockClear();
    fireEvent.drop(plan.parentElement!, { clientY: 100 });
    expect(onMove).not.toHaveBeenCalled();
  });
});

describe("other people's calendars on the grid (T-958)", () => {
  it("stand beside my meetings in their calendar's colour, with their name, and open when chosen", () => {
    const onOther = vi.fn();
    const binh = { key: "u2|x", userId: "u2", owner: "Binh", tone: "orange", title: "Review", startAt: "2027-03-01T09:00:00Z", endAt: "2027-03-01T10:00:00Z" };
    render(<DayTimeline meetingsOn={() => [meeting("m1", "Plan", "2027-03-01T09:00:00Z", "2027-03-01T10:00:00Z")]} othersOn={() => [binh]} onOther={onOther}
      days={[new Date("2027-03-01T00:00:00Z")]} timeZone="UTC" scale={30} />);
    const block = screen.getByRole("button", { name: /^Review, Binh, / });
    expect(block.getAttribute("data-category")).toBe("orange");
    expect(block.style.inlineSize).toContain("50%");
    expect(screen.getByText("Plan").parentElement!.style.inlineSize).toContain("50%");
    fireEvent.click(block);
    expect(onOther).toHaveBeenCalledWith(binh);
  });
});

describe("whole days on the grid (T-1008)", () => {
  it("stand in a row above the hours and open like the others", () => {
    const onOpen = vi.fn();
    const fair = { ...meeting("m1", "Trade fair", "2027-03-01T00:00:00Z", "2027-03-03T00:00:00Z"), allDay: true };
    const sync = meeting("m2", "Sync", "2027-03-01T09:00:00Z", "2027-03-01T09:30:00Z");
    const days = [new Date("2027-03-01T00:00:00Z"), new Date("2027-03-02T00:00:00Z")];
    render(<DayTimeline meetingsOn={(day) => day === days[0] ? [fair, sync] : [fair]} days={days} timeZone="UTC" scale={30} canMove={() => true} onMove={() => undefined} onOpen={onOpen} />);
    const row = screen.getByRole("group", { name: "calendar.allDay" });
    const shown = screen.getAllByRole("button", { name: "Trade fair" });
    expect(shown).toHaveLength(2);
    expect(shown.every((item) => row.contains(item))).toBe(true);
    expect(row.contains(screen.getByText("Sync"))).toBe(false);
    fireEvent.click(shown[1]!);
    expect(onOpen).toHaveBeenCalledWith(fair, days[1]);
  });
});
