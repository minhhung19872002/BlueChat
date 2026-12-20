import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { ScreenMarks } from "./ScreenMarks";

afterEach(cleanup);

describe("laser pointer on a shared screen (T-789)", () => {
  it("shows others' pointers and sends mine while the laser is on, putting it away on leaving", () => {
    const onPoint = vi.fn();
    const { container } = render(<ScreenMarks marks={[]} aspect={16 / 9} lasers={{ ann: { x: 5000, y: 2500, color: 1 } }} onMark={() => undefined} onPoint={onPoint} />);
    const dot = container.querySelector("ellipse.bc-laser")!;
    expect([dot.getAttribute("cx"), dot.getAttribute("cy")]).toEqual(["5000", "2500"]);
    const surface = container.querySelector("svg")!;
    surface.getBoundingClientRect = () => ({ left: 0, top: 0, width: 100, height: 100, right: 100, bottom: 100, x: 0, y: 0, toJSON: () => ({}) });
    fireEvent.pointerMove(surface, { clientX: 50, clientY: 50 });
    expect(onPoint).not.toHaveBeenCalled(); // a pen, not the laser
    fireEvent.click(screen.getByRole("button", { name: "Laser pointer" }));
    fireEvent.pointerMove(surface, { clientX: 25, clientY: 75 });
    expect(onPoint).toHaveBeenLastCalledWith([2500, 7500], 0);
    expect(container.querySelector("polyline.bc-laser-trail")).toBeTruthy();
    fireEvent.pointerLeave(surface);
    expect(onPoint).toHaveBeenLastCalledWith(null, 0);
  });
});
