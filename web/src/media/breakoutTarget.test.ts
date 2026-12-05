import { describe, expect, it } from "vitest";
import type { BreakoutState } from "../api/meetings";
import { breakoutTarget } from "./breakoutTarget";

const state = (open: boolean, myRoomId: string | null = "r1"): BreakoutState => ({
  meetingId: "m1", mainConversationId: "main", myRoomId,
  rooms: [
    { id: "r1", number: 1, name: "1", conversationId: "room1", open, closesAt: null, people: [] },
    { id: "r2", number: 2, name: "2", conversationId: "room2", open, closesAt: null, people: [] },
  ],
});

describe("where breakout rooms send me", () => {
  it("sends people to their open room and back to the main room when it closes", () => {
    expect(breakoutTarget(state(true), "main", false, false)).toBe("room1");
    expect(breakoutTarget(state(false), "room1", false, true)).toBe("main");
    expect(breakoutTarget(state(false), null, false, true)).toBe("main"); // the room's call already ended
    expect(breakoutTarget(state(true, null), "main", false, false)).toBe("main"); // not placed in a room
  });

  it("follows a move to another room while the rooms are open", () => {
    expect(breakoutTarget({ ...state(true), myRoomId: "r2" }, "room1", false, true)).toBe("room2");
  });

  it("leaves those who run the meeting where they are, except in a room that closed", () => {
    expect(breakoutTarget(state(true), "main", true, false)).toBe("main");
    expect(breakoutTarget(state(true), "room2", true, true)).toBe("room2");
    expect(breakoutTarget(state(false), "room2", true, true)).toBe("main");
  });
});
