import type { BreakoutState } from "../api/meetings";

/**
 * Where someone of a meeting belongs now that its breakout rooms changed (T-168–T-170): the chat whose call they should be
 * in. People go to their room while it is open and back to the main room otherwise. Those who run the meeting stay where
 * they are, except in a room they went into that has closed (back to the main room).
 *
 * @param here the chat of the call I am in, or null when the call just ended
 * @param inRoom I went into one of this meeting's breakout rooms
 */
export function breakoutTarget(state: BreakoutState, here: string | null, runs: boolean, inRoom: boolean): string {
  if (runs) {
    if (!inRoom) return here ?? state.mainConversationId;
    const room = state.rooms.find((r) => r.conversationId === here);
    return room?.open ? here! : state.mainConversationId;
  }
  const mine = state.rooms.find((r) => r.id === state.myRoomId);
  return mine?.open ? mine.conversationId : state.mainConversationId;
}
