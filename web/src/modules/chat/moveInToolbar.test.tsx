import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { moveInToolbar } from "./RichEditor";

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
});
