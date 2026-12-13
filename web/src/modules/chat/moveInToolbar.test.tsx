import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { moveInToolbar, rovingTabIndex } from "./RichEditor";

afterEach(cleanup);

describe("formatting toolbar keys (T-436)", () => {
  it("moves with the arrows, wraps round, and goes to the ends with Home and End, skipping what is disabled", () => {
    render(<div role="toolbar" onKeyDown={moveInToolbar}>
      <button type="button">Bold</button><button type="button" disabled>Off</button><select aria-label="Heading"><option>1</option></select><button type="button">Link</button>
    </div>);
    const bold = screen.getByRole("button", { name: "Bold" });
    bold.focus();
    fireEvent.keyDown(bold, { key: "ArrowRight" });
    expect(document.activeElement).toBe(screen.getByRole("combobox", { name: "Heading" }));
    fireEvent.keyDown(document.activeElement!, { key: "End" });
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Link" }));
    fireEvent.keyDown(document.activeElement!, { key: "ArrowRight" });
    expect(document.activeElement).toBe(bold);
    fireEvent.keyDown(bold, { key: "ArrowLeft" });
    expect(document.activeElement).toBe(screen.getByRole("button", { name: "Link" }));
    fireEvent.keyDown(document.activeElement!, { key: "Home" });
    expect(document.activeElement).toBe(bold);
  });

  it("leaves one control for Tab, the one in use (T-437)", () => {
    render(<div role="toolbar" data-testid="bar"><button type="button">A</button><button type="button" disabled>B</button><button type="button">C</button></div>);
    const bar = screen.getByTestId("bar");
    expect(rovingTabIndex(bar, 0)).toBe(0);
    const [a, , c] = screen.getAllByRole("button");
    expect([a!.tabIndex, c!.tabIndex]).toEqual([0, -1]);
    expect(rovingTabIndex(bar, c!)).toBe(1);
    expect([a!.tabIndex, c!.tabIndex]).toEqual([-1, 0]);
    expect(rovingTabIndex(bar, 9)).toBe(0); // out of range: the first
  });
});
