import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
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


describe("the day and the time are the real ones", () => {
  it("shades the right half hours on days the clocks change (BUG-297)", async () => {
    // Paris, 28 March 2027: 02:00 becomes 03:00, so 09:00 there is 07:00 UTC and the day has 23 hours.
    availability.mockResolvedValue([{ userId: "an", busy: [{ startAt: "2027-03-28T07:00:00Z", endAt: "2027-03-28T07:30:00Z", kind: 0 }] }]);
    const { unmount } = render(<Scheduler date="2027-03-28" timeZone="Europe/Paris" time="09:00" minutes={30} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />);
    expect(await screen.findByRole("button", { name: "09:00, An: Busy. Start the meeting at 09:00" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "08:00, An: Free. Start the meeting at 08:00" })).toBeTruthy();
    expect(availability).toHaveBeenLastCalledWith(["an"], "2027-03-27T23:00:00.000Z", "2027-03-28T22:00:00.000Z", undefined);
    unmount();
    // 31 October 2027: 03:00 becomes 02:00, so 09:00 is 08:00 UTC and the day has 25 hours.
    availability.mockResolvedValue([{ userId: "an", busy: [{ startAt: "2027-10-31T08:00:00Z", endAt: "2027-10-31T08:30:00Z", kind: 0 }] }]);
    render(<Scheduler date="2027-10-31" timeZone="Europe/Paris" time="09:00" minutes={30} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />);
    expect(await screen.findByRole("button", { name: "09:00, An: Busy. Start the meeting at 09:00" })).toBeTruthy();
    expect(availability).toHaveBeenLastCalledWith(["an"], "2027-10-30T22:00:00.000Z", "2027-10-31T23:00:00.000Z", undefined);
  });

  it("does not call people free at a time outside the grid, between its half hours or past midnight (BUG-298)", async () => {
    availability.mockResolvedValue([{ userId: "an", busy: [{ startAt: "2027-03-01T09:00:00Z", endAt: "2027-03-01T10:00:00Z", kind: 0 },
      { startAt: "2027-03-01T21:00:00Z", endAt: "2027-03-01T22:00:00Z", kind: 0 }, { startAt: "2027-03-02T00:00:00Z", endAt: "2027-03-02T01:00:00Z", kind: 0 }] }]);
    const at = (time: string, minutes: number) => <Scheduler date="2027-03-01" timeZone="UTC" time={time} minutes={minutes} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />;
    const { rerender } = render(at("21:00", 30));
    expect((await screen.findByRole("status")).textContent).toBe("Someone is busy or tentative at this time.");
    rerender(at("09:15", 15));
    expect(screen.getByRole("status").textContent).toBe("Someone is busy or tentative at this time.");
    rerender(at("10:00", 30));
    expect(screen.getByRole("status").textContent).toBe("Everyone is free at this time.");
    rerender(at("23:30", 60));
    expect((await screen.findByRole("status")).textContent).toBe("Someone is busy or tentative at this time.");
    expect(availability).toHaveBeenLastCalledWith(["an"], "2027-03-01T00:00:00.000Z", "2027-03-02T00:30:00.000Z", undefined);
  });

  it("stays on the page while the date is being typed (BUG-298)", () => {
    const { container } = render(<Scheduler date="" timeZone="UTC" time="09:00" minutes={30} onPick={vi.fn()} people={[{ userId: "an", label: "An" }]} />);
    expect(container.textContent).toBe("");
  });
});

describe("the chosen time where the attendees are (T-983)", () => {
  const people = [{ userId: "me", label: "You", self: true }, { userId: "an", label: "An" }, { userId: "binh", label: "Binh" }, { userId: "chi", label: "Chi" }];
  const zones = (an: string | null, binh: string | null, chi: string | null) => availability.mockResolvedValue([{ userId: "me", busy: [], timeZone: "Asia/Tokyo" },
    { userId: "an", busy: [], timeZone: an }, { userId: "binh", busy: [], timeZone: binh }, { userId: "chi", busy: [], timeZone: chi }]);
  const list = async () => within(await screen.findByRole("list", { name: "Local time for attendees" })).getAllByRole("listitem").map((item) => item.textContent);

  it("groups people by zone with their own time, says when it is night or another day for them, and never guesses a zone", async () => {
    zones("America/Los_Angeles", "Europe/Paris", null);
    render(<Scheduler date="2027-03-01" timeZone="Asia/Ho_Chi_Minh" time="14:30" minutes={60} onPick={vi.fn()} people={people} outside={["guest@partner.test"]} />);
    expect(await list()).toEqual([
      "An: 11:30 PM–12:30 AM, Sun, Feb 28 Night America/Los_Angeles (GMT-8)",
      "Binh: 08:30 AM–09:30 AM Europe/Paris (GMT+1)",
      "Time zone unknown: Chi, guest@partner.test"]);
    // Nobody is busy, but the line that says so also says for whom it is night.
    expect(screen.getByRole("status").textContent).toBe("Everyone is free at this time. It is night (22:00–07:00) for: An.");
  });

  it("follows the clocks of each place, which do not change on the same day", async () => {
    // New York changes on 14 March 2027, Paris on the 28th: in between they are five hours apart, not six.
    zones("America/New_York", "America/New_York", "Europe/Paris");
    const at = (date: string) => <Scheduler date={date} timeZone="Europe/Paris" time="15:00" minutes={30} repeats onPick={vi.fn()} people={people} />;
    const { rerender } = render(at("2027-03-12"));
    expect((await list())[0]).toBe("An, Binh: 09:00 AM–09:30 AM America/New_York (GMT-5)");
    rerender(at("2027-03-15"));
    expect((await list())[0]).toBe("An, Binh: 10:00 AM–10:30 AM America/New_York (GMT-4)");
    rerender(at("2027-03-29"));
    expect((await list())[0]).toBe("An, Binh: 09:00 AM–09:30 AM America/New_York (GMT-4)");
    expect(screen.getByText("These are the times of the first meeting; later ones can differ where the clocks change.")).toBeTruthy();
  });

  it("says nothing when everyone's clock shows the same, and only that the zone is unknown for people outside", async () => {
    zones("Asia/Bangkok", "Asia/Ho_Chi_Minh", "Asia/Ho_Chi_Minh");
    const { rerender } = render(<Scheduler date="2027-03-01" timeZone="Asia/Ho_Chi_Minh" time="02:00" minutes={30} onPick={vi.fn()} people={people} />);
    expect((await screen.findByRole("status")).textContent).toBe("Everyone is free at this time.");
    expect(screen.queryByRole("list")).toBeNull();
    rerender(<Scheduler date="2027-03-01" timeZone="Asia/Ho_Chi_Minh" time="02:00" minutes={30} onPick={vi.fn()} people={[]} outside={["guest@partner.test"]} />);
    expect(await list()).toEqual(["Time zone unknown: guest@partner.test"]);
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("suggests times that are night for nobody, unless there are no others", async () => {
    zones("Europe/Paris", null, null);
    const at = (minutes: number) => <Scheduler date="2027-03-01" timeZone="Asia/Ho_Chi_Minh" time="09:00" minutes={minutes} onPick={vi.fn()} people={people} />;
    const { rerender } = render(at(30));
    // 13:00 in Vietnam is 07:00 in Paris.
    expect((await screen.findByText("Suggested times:")).textContent).toContain("13:0013:3014:00");
    rerender(at(480));
    expect(screen.getByText("Suggested times:").textContent).toContain("07:0007:3008:00");
  });

  it("does not call someone just added unknown while their answer is on its way", async () => {
    zones("Europe/Paris", null, null);
    const props = { date: "2027-03-01", timeZone: "Asia/Ho_Chi_Minh", time: "15:00", minutes: 30, onPick: vi.fn() };
    const { rerender } = render(<Scheduler {...props} people={people.slice(0, 2)} />);
    expect(await list()).toHaveLength(1);
    availability.mockReturnValue(new Promise(() => undefined));
    rerender(<Scheduler {...props} people={people.slice(0, 3)} />);
    expect(await list()).toEqual(["An: 09:00 AM–09:30 AM Europe/Paris (GMT+1)"]);
  });
});
