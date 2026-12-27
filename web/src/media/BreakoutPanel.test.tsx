import { readFileSync } from "node:fs";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallInfo } from "../api/calls";
import type { BreakoutState } from "../api/meetings";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
}));
const breakouts = vi.fn();
const createBreakouts = vi.fn();
const assignBreakout = vi.fn();
const openBreakouts = vi.fn();
const closeBreakouts = vi.fn();
const announceToBreakouts = vi.fn();
const renameBreakout = vi.fn();
const addBreakout = vi.fn();
const setBreakoutAutoMove = vi.fn();
const setBreakoutManagers = vi.fn();
const takeBreakoutControl = vi.fn();
const deleteBreakout = vi.fn();
const chooseBreakout = vi.fn();
const shuffleBreakouts = vi.fn();
const importBreakouts = vi.fn();
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: {
    breakouts: (id: string) => breakouts(id), createBreakouts: (...a: unknown[]) => createBreakouts(...a), assignBreakout: (...a: unknown[]) => assignBreakout(...a),
    openBreakouts: (...a: unknown[]) => openBreakouts(...a), closeBreakouts: (...a: unknown[]) => closeBreakouts(...a),
    announceToBreakouts: (...a: unknown[]) => announceToBreakouts(...a), renameBreakout: (...a: unknown[]) => renameBreakout(...a),
    chooseBreakout: (...a: unknown[]) => chooseBreakout(...a), addBreakout: (...a: unknown[]) => addBreakout(...a),
    deleteBreakout: (...a: unknown[]) => deleteBreakout(...a), setBreakoutAutoMove: (...a: unknown[]) => setBreakoutAutoMove(...a),
    setBreakoutManagers: (...a: unknown[]) => setBreakoutManagers(...a), takeBreakoutControl: (...a: unknown[]) => takeBreakoutControl(...a),
    shuffleBreakouts: (...a: unknown[]) => shuffleBreakouts(...a), importBreakouts: (...a: unknown[]) => importBreakouts(...a),
  },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });

const { BreakoutPanel } = await import("./BreakoutPanel");
const { BreakoutChooser, useChoosableRooms } = await import("./BreakoutChooser");

const call: CallInfo = {
  id: "c1", conversationId: "main", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
  participants: [
    { userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
    { userId: "an", response: 1, joinedAt: "", role: 2, displayName: "An" },
    { userId: "bo", response: 1, joinedAt: "", role: 1, displayName: "Bo" },
  ],
};
const rooms = (open: boolean): BreakoutState => ({
  meetingId: "m1", mainConversationId: "main", myRoomId: null,
  rooms: [
    { id: "r1", number: 1, name: "1", conversationId: "room1", open, closesAt: open ? "2026-12-06T10:30:00Z" : null, people: [{ userId: "an", displayName: "An" }] },
    { id: "r2", number: 2, name: "2", conversationId: "room2", open, closesAt: null, people: [] },
  ],
});

describe("breakout rooms panel", () => {
  it("lets the organiser create rooms people choose themselves (T-168)", async () => {
    breakouts.mockResolvedValueOnce({ meetingId: "m1", mainConversationId: "main", myRoomId: null, rooms: [] });
    createBreakouts.mockResolvedValue({ ...rooms(false), selfSelect: true });
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="main" onSwitch={() => undefined} onClose={() => undefined} />);
    fireEvent.click(await screen.findByLabelText("Let people choose a room"));
    fireEvent.click(screen.getByRole("button", { name: "Create rooms" }));
    await waitFor(() => expect(createBreakouts).toHaveBeenCalledWith("m1", 2, false, true));
    expect(await screen.findByText("People choose their own room.")).toBeTruthy();
  });

  it("shows people the open rooms to join, switch between and leave when they choose (T-168)", async () => {
    const Probe = ({ enabled }: { enabled: boolean }) => {
      const state = useChoosableRooms("m1", enabled);
      return state ? <BreakoutChooser state={state} onChosen={() => undefined} onClose={() => undefined} /> : <p>none</p>;
    };
    breakouts.mockResolvedValue(rooms(true));
    const { unmount } = render(<Probe enabled />);
    expect(await screen.findByText("none")).toBeTruthy();
    unmount();
    expect(breakouts).toHaveBeenCalledTimes(1);

    breakouts.mockResolvedValue({ ...rooms(true), selfSelect: true });
    chooseBreakout.mockResolvedValue({ ...rooms(true), selfSelect: true, myRoomId: "r1" });
    render(<Probe enabled />);
    fireEvent.click(await screen.findByRole("button", { name: "Join room 2" }));
    await waitFor(() => expect(chooseBreakout).toHaveBeenCalledWith("m1", "r2"));

    breakouts.mockResolvedValue({ ...rooms(true), selfSelect: true, myRoomId: "r1" });
    act(() => handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })));
    expect(await screen.findByText("You're here")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Switch to room 2" }));
    await waitFor(() => expect(chooseBreakout).toHaveBeenCalledWith("m1", "r2"));
    fireEvent.click(screen.getByRole("button", { name: "Back to the main room" }));
    await waitFor(() => expect(chooseBreakout).toHaveBeenCalledWith("m1", null));

    breakouts.mockResolvedValue({ ...rooms(false), selfSelect: true });
    act(() => handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })));
    expect(await screen.findByText("none")).toBeTruthy();
  });

  it("goes back to the main meeting as that, not as into another room (BUG-226)", async () => {
    breakouts.mockResolvedValue(rooms(true));
    const onSwitch = vi.fn();
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="room1" onSwitch={onSwitch} onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Back to the main room" }));
    expect(onSwitch).toHaveBeenCalledWith("main", true);
  });

  it("creates rooms, moves people, opens with a timer, announces, joins a room and closes them", async () => {
    breakouts.mockResolvedValueOnce({ meetingId: "m1", mainConversationId: "main", myRoomId: null, rooms: [] });
    createBreakouts.mockResolvedValue(rooms(false));
    assignBreakout.mockResolvedValue(rooms(false));
    openBreakouts.mockResolvedValue(rooms(true));
    announceToBreakouts.mockResolvedValue(rooms(true));
    closeBreakouts.mockResolvedValue(rooms(false));
    const onSwitch = vi.fn();
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="main" onSwitch={onSwitch} onClose={() => undefined} />);

    fireEvent.change(await screen.findByLabelText("Rooms"), { target: { value: "2" } });
    fireEvent.click(screen.getByRole("button", { name: "Create rooms" }));
    await waitFor(() => expect(createBreakouts).toHaveBeenCalledWith("m1", 2, true, false));
    expect((await screen.findAllByText("Room 1")).length).toBeGreaterThan(0);

    // Only people who do not run the meeting are placed; An is in room 1, Bo moves to room 2.
    const assign = screen.getByRole("group", { name: "Who goes where" });
    expect(within(assign).queryByLabelText("Organiser")).toBeNull();
    expect((within(assign).getByLabelText("An") as HTMLSelectElement).value).toBe("r1");
    fireEvent.change(within(assign).getByLabelText("Bo"), { target: { value: "r2" } });
    await waitFor(() => expect(assignBreakout).toHaveBeenCalledWith("m1", "bo", "r2"));
    // T-712: add one room; delete a closed one.
    addBreakout.mockResolvedValue(rooms(false));
    fireEvent.click(screen.getByRole("button", { name: "Add room" }));
    await waitFor(() => expect(addBreakout).toHaveBeenCalledWith("m1"));
    deleteBreakout.mockResolvedValue(rooms(false));
    fireEvent.click(screen.getByRole("button", { name: "Delete room 2" }));
    await waitFor(() => expect(deleteBreakout).toHaveBeenCalledWith("m1", "r2"));
    // T-713: on unless turned off.
    setBreakoutAutoMove.mockResolvedValue({ ...rooms(false), autoMove: false });
    const autoMove = screen.getByRole("checkbox", { name: "Automatically move people to rooms" }) as HTMLInputElement;
    expect(autoMove.checked).toBe(true);
    fireEvent.click(autoMove);
    await waitFor(() => expect(setBreakoutAutoMove).toHaveBeenCalledWith("m1", false));
    await waitFor(() => expect((screen.getByRole("checkbox", { name: "Automatically move people to rooms" }) as HTMLInputElement).checked).toBe(false));

    fireEvent.change(screen.getByLabelText("Close after (minutes)"), { target: { value: "15" } });
    fireEvent.click(screen.getByRole("button", { name: "Open rooms" }));
    await waitFor(() => expect(openBreakouts).toHaveBeenCalledWith("m1", 15));
    fireEvent.change(await screen.findByRole("textbox", { name: "Message to every room" }), { target: { value: "Wrap up" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(announceToBreakouts).toHaveBeenCalledWith("m1", "Wrap up"));
    expect(screen.queryByRole("button", { name: "Delete room 2" })).toBeNull(); // open rooms are closed first

    renameBreakout.mockResolvedValue(rooms(true));
    vi.spyOn(window, "prompt").mockReturnValue("Budget");
    fireEvent.click(screen.getByRole("button", { name: "Rename room 2" }));
    await waitFor(() => expect(renameBreakout).toHaveBeenCalledWith("m1", "r2", "Budget"));

    fireEvent.click(screen.getAllByRole("button", { name: "Join" })[0]!);
    expect(onSwitch).toHaveBeenCalledWith("room1", false);
    fireEvent.click(screen.getByRole("button", { name: "Close rooms" }));
    await waitFor(() => expect(closeBreakouts).toHaveBeenCalledWith("m1"));

    // Someone else changed the rooms: the panel looks again.
    breakouts.mockResolvedValueOnce(rooms(true));
    act(() => handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })));
    await waitFor(() => expect(breakouts).toHaveBeenCalledTimes(2));
  });
});

describe("breakout rooms set up before the meeting (T-715)", () => {
  it("places the invitees and leaves opening the rooms to the meeting", async () => {
    breakouts.mockResolvedValue({ ...rooms(false), manages: true, inControl: true, managers: [] });
    render(<BreakoutPanel meetingId="m1" invitees={[{ userId: "an", displayName: "An" }, { userId: "cy", displayName: "Cy" }]} onClose={() => undefined} />);
    const assign = await screen.findByRole("group", { name: "Who goes where" });
    expect((within(assign).getByLabelText("An") as HTMLSelectElement).value).toBe("r1");
    fireEvent.change(within(assign).getByLabelText("Cy"), { target: { value: "r2" } });
    await waitFor(() => expect(assignBreakout).toHaveBeenCalledWith("m1", "cy", "r2"));
    expect(screen.getByText("Rooms open during the meeting.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Open rooms" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Join" })).toBeNull();
  });

  it("lets the organiser choose who will manage the rooms, among the invited presenters (T-976)", async () => {
    const before = { ...rooms(false), manages: true, inControl: true, managers: [], presenters: [{ userId: "cy", displayName: "Cy" }] };
    breakouts.mockResolvedValue(before);
    setBreakoutManagers.mockResolvedValue({ ...before, managers: [{ userId: "cy", displayName: "Cy" }] });
    render(<BreakoutPanel meetingId="m1" invitees={[{ userId: "an", displayName: "An" }, { userId: "cy", displayName: "Cy" }]} onClose={() => undefined} />);
    const managers = await screen.findByRole("group", { name: "Presenters who manage rooms" });
    expect(within(managers).queryByLabelText("An")).toBeNull();
    fireEvent.click(within(managers).getByLabelText("Cy"));
    await waitFor(() => expect(setBreakoutManagers).toHaveBeenCalledWith("m1", ["cy"]));
    await waitFor(() => expect(within(screen.getByRole("group", { name: "Who goes where" })).queryByLabelText("Cy")).toBeNull());
  });
});

describe("the panel opened from the calendar (BUG-247)", () => {
  it("shows the rooms on the dialog's own surface, not on the call's dark one", async () => {
    const style = document.head.appendChild(document.createElement("style"));
    style.textContent = readFileSync("src/media/calls.css", "utf8");
    try {
      breakouts.mockResolvedValue(rooms(false));
      const backgroundIn = async (frame?: string) => {
        const view = render(<BreakoutPanel meetingId="m1" frame={frame} invitees={[{ userId: "an", displayName: "An" }]} onClose={() => undefined} />);
        const room = (await screen.findAllByRole("listitem"))[0]!;
        const background = getComputedStyle(room).backgroundColor;
        view.unmount();
        return background;
      };
      expect(await backgroundIn()).toBe("rgb(36, 52, 79)");
      expect(await backgroundIn("bc-meeting-dialog")).not.toBe("rgb(36, 52, 79)");
    } finally { style.remove(); }
  });
});

describe("breakout room managers (T-714)", () => {
  it("lets the organiser make a presenter a manager, who is not placed in a room", async () => {
    breakouts.mockResolvedValue({ ...rooms(false), manages: true, inControl: true, managers: [] });
    setBreakoutManagers.mockResolvedValue({ ...rooms(false), manages: true, inControl: true, managers: [{ userId: "bo", displayName: "Bo" }] });
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="main" onSwitch={() => undefined} onClose={() => undefined} />);
    const managers = await screen.findByRole("group", { name: "Presenters who manage rooms" });
    expect(within(managers).queryByLabelText("An")).toBeNull(); // attendees cannot manage
    fireEvent.click(within(managers).getByLabelText("Bo"));
    await waitFor(() => expect(setBreakoutManagers).toHaveBeenCalledWith("m1", ["bo"]));
    await waitFor(() => expect(within(screen.getByRole("group", { name: "Who goes where" })).queryByLabelText("Bo")).toBeNull());
  });

  it("shows a manager who has control and lets them take it", async () => {
    breakouts.mockResolvedValue({ ...rooms(false), manages: true, inControl: false, controller: { userId: "cy", displayName: "Cy" }, managers: [] });
    takeBreakoutControl.mockResolvedValue({ ...rooms(false), manages: true, inControl: true, controller: { userId: "bo", displayName: "Bo" }, managers: [] });
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="main" onSwitch={() => undefined} onClose={() => undefined} organizer={false} />);
    expect(await screen.findByText("Cy is managing the rooms")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Open rooms" }).matches(":disabled")).toBe(true);
    expect(screen.queryByRole("group", { name: "Presenters who manage rooms" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Manage rooms" }));
    await waitFor(() => expect(takeBreakoutControl).toHaveBeenCalledWith("m1"));
    await waitFor(() => expect(screen.getByRole("button", { name: "Open rooms" }).matches(":disabled")).toBe(false));
  });
});

describe("breakout rooms turned off by the organiser's meeting policy (T-615)", () => {
  it("says so instead of offering to create rooms", async () => {
    breakouts.mockResolvedValue({ meetingId: "m1", mainConversationId: "main", rooms: [], myRoomId: null, allowed: false } satisfies BreakoutState);
    render(<BreakoutPanel meetingId="m1" call={call} inConversation="main" onSwitch={() => undefined} onClose={() => undefined} />);
    expect(await screen.findByText("Breakout rooms are turned off for this meeting by its organiser's meeting policy.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Create rooms" })).toBeNull();
  });
});

describe("placing people in breakout rooms (T-1022)", () => {
  const state = (an: boolean): BreakoutState => { const s = rooms(false); return { ...s, rooms: s.rooms.map((r, i) => ({ ...r, people: an && i === 0 ? [{ userId: "an", displayName: "An" }] : [] })) }; };

  it("shuffles everyone, or only those without a room once some have one", async () => {
    breakouts.mockResolvedValue(state(false));
    shuffleBreakouts.mockResolvedValue(state(true));
    render(<BreakoutPanel meetingId="m1" call={call} onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Shuffle everyone" }));
    expect(shuffleBreakouts).toHaveBeenCalledWith("m1", false);
    fireEvent.click(await screen.findByRole("button", { name: "Shuffle only people without a room" }));
    expect(shuffleBreakouts).toHaveBeenLastCalledWith("m1", true);
  });

  it("makes rooms from a CSV file and says who isn't in the meeting, or what is wrong with the file", async () => {
    breakouts.mockResolvedValue({ ...rooms(false), rooms: [] });
    importBreakouts.mockResolvedValueOnce({ state: state(true), placed: 1, notInMeeting: ["em@x.test"] });
    render(<BreakoutPanel meetingId="m1" call={call} onClose={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Import from CSV" })).toBeTruthy();
    const pick = (text: string) => fireEvent.change(screen.getByTestId("breakout-csv"), { target: { files: [{ name: "rooms.csv", text: () => Promise.resolve(text) }] } });
    pick("Sales,an@x.test");
    expect((await screen.findByRole("status")).textContent).toBe("People placed in rooms: 1. Not in this meeting: em@x.test");
    expect(importBreakouts).toHaveBeenCalledWith("m1", "Sales,an@x.test");
    const { ApiError } = await import("../api/errors");
    importBreakouts.mockRejectedValueOnce(Object.assign(Object.create(ApiError.prototype) as Error, { message: "The file needs a room name." }));
    pick("x");
    expect((await screen.findByRole("alert")).textContent).toBe("The file needs a room name.");
  });
});
