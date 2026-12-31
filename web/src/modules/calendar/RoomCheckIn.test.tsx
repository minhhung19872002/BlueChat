import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import i18n from "../../i18n";
import type { Meeting } from "../../api/meetings";
import type { SystemEvent } from "../../api/types";
import { answeredRooms, roomEvent } from "../chat/roomEvents";
import { systemText } from "../chat/systemText";

const checkInToRoom = vi.fn();
vi.mock("../../api/meetings", () => ({ meetingsApi: { checkInToRoom } }));
const { MeetingRoomCheckIn } = await import("./RoomCheckIn");
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const at = (minutes: number) => new Date(Date.now() + minutes * 60_000).toISOString();
const meeting = (over: Partial<Meeting>) => ({ id: "m", startAt: at(5), endAt: at(65), roomId: "r", roomName: "Lotus", roomReleaseMinutes: 10, roomCheckIn: null, cancelled: false, ...over }) as Meeting;
const show = (over: Partial<Meeting>) => render(<QueryClientProvider client={new QueryClient()}><MeetingRoomCheckIn meeting={meeting(over)} /></QueryClientProvider>);
const button = () => screen.queryByRole("button", { name: "Check in to the room" });

describe("checking in to a meeting's room (T-1049)", () => {
  it("offers it from 20 minutes before the start until the end, where the room asks for it", () => {
    for (const [over, offered] of [[{}, true], [{ startAt: at(25) }, false], [{ startAt: at(-70), endAt: at(-10) }, false], [{ roomReleaseMinutes: null }, false],
      [{ roomId: null }, false], [{ cancelled: true }, false]] as [Partial<Meeting>, boolean][]) {
      show(over);
      expect(button() !== null).toBe(offered);
      cleanup();
    }
    show({ roomCheckIn: 1 });
    expect(screen.getByText("Checked in")).toBeTruthy();
    cleanup();
    show({ roomCheckIn: 2, roomId: null });
    expect(screen.getByText("Room released: nobody checked in")).toBeTruthy();
  });

  it("checks in for that time, and says why when it is refused", async () => {
    const startAt = at(5);
    checkInToRoom.mockRejectedValueOnce(new Error("no"));
    show({ startAt });
    fireEvent.click(button()!);
    expect(await screen.findByRole("alert")).toBeTruthy();
    checkInToRoom.mockResolvedValueOnce({});
    fireEvent.click(button()!);
    await waitFor(() => expect(button()).toBeNull());
    expect(checkInToRoom).toHaveBeenLastCalledWith("m", startAt);
  });

  it("reads the chat's lines about a room", () => {
    const event = (type: SystemEvent["type"]): SystemEvent => ({ type, actorId: "a", userIds: [], title: "m|2027-01-04T09:00:00Z|2027-01-04T09:10:00Z|A | B" });
    expect(roomEvent(event("room.checkIn").title)?.room).toBe("A | B");
    expect(roomEvent("odd")).toBeNull();
    expect(answeredRooms([event("room.checkIn"), null]).size).toBe(0);
    expect(answeredRooms([event("room.checkIn"), event("room.checkedIn")]).has("m|2027-01-04T09:00:00Z")).toBe(true);
    expect(systemText(event("room.checkIn"), String, i18n.t)).toMatch(/^Is someone in A \| B\? If nobody checks in by \d\d:10/);
    expect(systemText(event("room.released"), String, i18n.t)).toBe("Nobody checked in to A | B, so the room was released.");
  });
});
