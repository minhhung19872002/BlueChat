import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { MiniMonth } from "./MiniMonth";

afterEach(cleanup);

describe("navigation pane mini month (T-778)", () => {
  it("shows the selected day's month, moves by month on its own and picks a day", () => {
    const onPick = vi.fn();
    const day = new Date(Date.UTC(2026, 11, 20));
    render(<MiniMonth selection={day} today={day} firstDay={1} onPick={onPick} />);
    expect(screen.getByRole("grid", { name: "December 2026" })).toBeTruthy();
    // Monday first: 30 November 2026 opens the grid.
    expect(screen.getAllByRole("gridcell")[0]!.textContent).toBe("30");
    expect(screen.getByRole("gridcell", { selected: true }).textContent).toBe("20");
    fireEvent.click(screen.getByRole("button", { name: "Next month" }));
    expect(screen.getByRole("grid", { name: "January 2027" })).toBeTruthy();
    fireEvent.click(screen.getByRole("gridcell", { name: /15.*2027|2027.*15/ }));
    expect(onPick).toHaveBeenCalledWith(new Date(Date.UTC(2027, 0, 15)));
  });
});
