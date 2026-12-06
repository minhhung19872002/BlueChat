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
vi.mock("../api/meetings", async (original) => ({
  ...(await original<typeof import("../api/meetings")>()),
  meetingsApi: {
    breakouts: (id: string) => breakouts(id), createBreakouts: (...a: unknown[]) => createBreakouts(...a), assignBreakout: (...a: unknown[]) => assignBreakout(...a),
    openBreakouts: (...a: unknown[]) => openBreakouts(...a), closeBreakouts: (...a: unknown[]) => closeBreakouts(...a),
    announceToBreakouts: (...a: unknown[]) => announceToBreakouts(...a), renameBreakout: (...a: unknown[]) => renameBreakout(...a),
  },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); handlers.clear(); });

const { BreakoutPanel } = await import("./BreakoutPanel");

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
    await waitFor(() => expect(createBreakouts).toHaveBeenCalledWith("m1", 2, true));
    expect((await screen.findAllByText("Room 1")).length).toBeGreaterThan(0);

    // Only people who do not run the meeting are placed; An is in room 1, Bo moves to room 2.
    const assign = screen.getByRole("group", { name: "Who goes where" });
    expect(within(assign).queryByLabelText("Organiser")).toBeNull();
    expect((within(assign).getByLabelText("An") as HTMLSelectElement).value).toBe("r1");
    fireEvent.change(within(assign).getByLabelText("Bo"), { target: { value: "r2" } });
    await waitFor(() => expect(assignBreakout).toHaveBeenCalledWith("m1", "bo", "r2"));

    fireEvent.change(screen.getByLabelText("Close after (minutes)"), { target: { value: "15" } });
    fireEvent.click(screen.getByRole("button", { name: "Open rooms" }));
    await waitFor(() => expect(openBreakouts).toHaveBeenCalledWith("m1", 15));
    fireEvent.change(await screen.findByRole("textbox", { name: "Message to every room" }), { target: { value: "Wrap up" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(announceToBreakouts).toHaveBeenCalledWith("m1", "Wrap up"));

    renameBreakout.mockResolvedValue(rooms(true));
    vi.spyOn(window, "prompt").mockReturnValue("Budget");
    fireEvent.click(screen.getByRole("button", { name: "Rename room 2" }));
    await waitFor(() => expect(renameBreakout).toHaveBeenCalledWith("m1", "r2", "Budget"));

    fireEvent.click(screen.getAllByRole("button", { name: "Join" })[0]!);
    expect(onSwitch).toHaveBeenCalledWith("room1");
    fireEvent.click(screen.getByRole("button", { name: "Close rooms" }));
    await waitFor(() => expect(closeBreakouts).toHaveBeenCalledWith("m1"));

    // Someone else changed the rooms: the panel looks again.
    breakouts.mockResolvedValueOnce(rooms(true));
    act(() => handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })));
    await waitFor(() => expect(breakouts).toHaveBeenCalledTimes(2));
  });
});
