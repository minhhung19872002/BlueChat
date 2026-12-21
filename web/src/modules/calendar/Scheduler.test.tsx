import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const availability = vi.fn();
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { availability: (...args: unknown[]) => availability(...args) as Promise<unknown> },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { Scheduler } = await import("./Scheduler");

describe("scheduler (T-347)", () => {
  it("shades busy and tentative half hours per person, says whether everyone is free, and moves the meeting to a chosen time", async () => {
    availability.mockResolvedValue([
      { userId: "me", busy: [] },
      { userId: "an", busy: [{ startAt: "2027-03-01T09:00:00Z", endAt: "2027-03-01T10:00:00Z", kind: 0 },
        { startAt: "2027-03-01T11:00:00Z", endAt: "2027-03-01T11:30:00Z", kind: 1 },
        { startAt: "2027-03-01T15:00:00Z", endAt: "2027-03-01T15:30:00Z", kind: 2 }] },
    ]);
    const onPick = vi.fn();
    const { rerender } = render(<Scheduler date="2027-03-01" timeZone="UTC" time="09:00" minutes={30} onPick={onPick}
      people={[{ userId: "me", label: "You" }, { userId: "an", label: "An" }]} />);
    expect(await screen.findByRole("button", { name: "09:00, An: Busy. Start the meeting at 09:00" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "09:30, An: Busy. Start the meeting at 09:30" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "11:00, An: Tentative. Start the meeting at 11:00" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "10:00, An: Free. Start the meeting at 10:00" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "15:00, An: Out of office. Start the meeting at 15:00" })).toBeTruthy();
    expect(screen.getByRole("status").textContent).toBe("Someone is busy or tentative at this time.");
    expect(availability).toHaveBeenCalledWith(["me", "an"], "2027-03-01T00:00:00.000Z", "2027-03-02T00:00:00.000Z", undefined);

    fireEvent.click(screen.getByRole("button", { name: "10:00, You: Free. Start the meeting at 10:00" }));
    expect(onPick).toHaveBeenCalledWith("10:00");
    rerender(<Scheduler date="2027-03-01" timeZone="UTC" time="10:00" minutes={60} onPick={onPick}
      people={[{ userId: "me", label: "You" }, { userId: "an", label: "An" }]} />);
    expect(screen.getByRole("status").textContent).toBe("Everyone is free at this time.");
  });

  it("greys the time outside someone's work hours and says so (T-485)", async () => {
    availability.mockResolvedValue([
      { userId: "an", busy: [{ startAt: "2027-03-01T00:00:00Z", endAt: "2027-03-01T09:00:00Z", kind: 3 },
        { startAt: "2027-03-01T17:00:00Z", endAt: "2027-03-02T00:00:00Z", kind: 3 }] },
    ]);
    const { rerender } = render(<Scheduler date="2027-03-01" timeZone="UTC" time="08:00" minutes={30} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />);
    expect(await screen.findByRole("button", { name: "08:00, An: Outside work hours. Start the meeting at 08:00" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "09:00, An: Free. Start the meeting at 09:00" })).toBeTruthy();
    expect(screen.getByRole("status").textContent).toBe("Someone is outside their work hours at this time.");
    rerender(<Scheduler date="2027-03-01" timeZone="UTC" time="09:00" minutes={30} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />);
    expect(screen.getByRole("status").textContent).toBe("Everyone is free at this time.");
  });

  it("shows nothing until someone is invited", () => {
    const { container } = render(<Scheduler date="2027-03-01" timeZone="UTC" time="09:00" minutes={30} onPick={vi.fn()} people={[]} />);
    expect(container.textContent).toBe("");
    expect(availability).not.toHaveBeenCalled();
  });
});

describe("suggested times (T-856)", () => {
  it("suggests the first times everyone is free for the whole meeting, and Alt+Shift+S goes to the next one", async () => {
    availability.mockResolvedValue([
      { userId: "me", busy: [{ startAt: "2027-03-01T07:00:00Z", endAt: "2027-03-01T08:00:00Z", kind: 0 }] },
      { userId: "an", busy: [{ startAt: "2027-03-01T08:30:00Z", endAt: "2027-03-01T09:00:00Z", kind: 1 }] },
    ]);
    const onPick = vi.fn();
    render(<Scheduler date="2027-03-01" timeZone="UTC" time="12:00" minutes={60} onPick={onPick}
      people={[{ userId: "me", label: "You" }, { userId: "an", label: "An" }]} />);
    // 08:00 would run into An's tentative 08:30; 09:00 onwards is free for an hour.
    expect((await screen.findByText("Suggested times:")).parentElement?.textContent).toContain("09:0009:3010:00");
    fireEvent.click(screen.getByRole("button", { name: "09:30" }));
    expect(onPick).toHaveBeenLastCalledWith("09:30");
    fireEvent.keyDown(window, { code: "KeyS", altKey: true, shiftKey: true });
    expect(onPick).toHaveBeenLastCalledWith("09:00");
  });
});

