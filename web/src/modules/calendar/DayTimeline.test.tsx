import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
// jsdom has no DragEvent: a mouse event carries clientY the same way.
if (!("DragEvent" in window)) Object.defineProperty(window, "DragEvent", { value: class extends MouseEvent {}, configurable: true });
afterEach(() => cleanup());
const { DayTimeline } = await import("./DayTimeline");

const meeting = (id: string, title: string, startAt: string, endAt: string) => ({ id, title, startAt, endAt, cancelled: false } as unknown as Meeting);

describe("day timeline: drag a meeting to a new time (T-796)", () => {
  it("drops a meeting I may move on the step of the scale it lands on, keeping where it was grabbed", () => {
    const onMove = vi.fn();
    const mine = meeting("m1", "Plan", "2027-03-01T09:00:00Z", "2027-03-01T09:30:00Z");
    const theirs = meeting("m2", "Their sync", "2027-03-01T11:00:00Z", "2027-03-01T12:00:00Z");
    render(<DayTimeline meetings={[mine, theirs]} day={new Date("2027-03-01T00:00:00Z")} timeZone="UTC" scale={30}
      canMove={(m) => m.id === "m1"} onMove={onMove} />);
    const plan = screen.getByText("Plan");
    expect(plan.getAttribute("draggable")).toBe("true");
    expect(screen.getByText("Their sync").getAttribute("draggable")).toBeNull();
    // 30-minute rows of 24 px: 0.8 px a minute. Grabbed 8 px below its top, dropped 488 px further down: 10:00 + 10 min → 10:00.
    fireEvent.dragStart(plan, { clientY: 8 });
    fireEvent.drop(plan.parentElement!, { clientY: 8 + 0.8 * 610 });
    expect(onMove).toHaveBeenCalledWith(mine, 600);
    // Something else dropped (a file, another tab's text) moves nothing.
    onMove.mockClear();
    fireEvent.drop(plan.parentElement!, { clientY: 100 });
    expect(onMove).not.toHaveBeenCalled();
  });
});
