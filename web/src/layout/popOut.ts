/**
 * A chat on its own in another window (T-351), as Teams' "Pop out chat": the window shows only that conversation, without the app bar,
 * the top bar or the chat list. Marked by `popout=1` in its address.
 */
export function isPopOutWindow(search: string = window.location.search): boolean {
  return new URLSearchParams(search).get("popout") === "1";
}

export function popOut(conversationId: string): void {
  window.open(`${window.location.origin}/chat?c=${encodeURIComponent(conversationId)}&popout=1`, `bc-chat-${conversationId}`, "popup,width=520,height=760");
}

/** A meeting's notes in a window of their own (T-702), beside the call. */
export function popOutMeetingNotes(meetingId: string): void {
  window.open(`${window.location.origin}/meeting-notes/${encodeURIComponent(meetingId)}?popout=1`, `bc-notes-${meetingId}`, "popup,width=640,height=760");
}

/** A new chat in a window of its own (T-451): the pop-out window opens on "New chat", and becomes the chat once it is started. */
export function popOutNewChat(): void {
  window.open(`${window.location.origin}/chat?new=1&popout=1`, "bc-chat-new", "popup,width=520,height=760");
}
