import { useEffect } from "react";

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

/**
 * A channel conversation in a window of its own (T-752; Microsoft Support "View or open a full channel conversation in a new window",
 * read 2026-12-20: "Open conversation in new window"): the post with all its replies, which can be resized beside the app.
 */
export function popOutChannelPost(teamId: string, channelId: string, postId: string): void {
  const query = `team=${encodeURIComponent(teamId)}&channel=${encodeURIComponent(channelId)}&post=${encodeURIComponent(postId)}`;
  window.open(`${window.location.origin}/teams?${query}&popout=1`, `bc-post-${postId}`, "popup,width=640,height=800");
}

/** A meeting's notes in a window of their own (T-702), beside the call. */
export function popOutMeetingNotes(meetingId: string): void {
  window.open(`${window.location.origin}/meeting-notes/${encodeURIComponent(meetingId)}?popout=1`, `bc-notes-${meetingId}`, "popup,width=640,height=760");
}

/** A meeting's recap in a window of its own (T-879): "Open meeting recap in new window". */
export function popOutRecap(meetingId: string): void {
  window.open(`${window.location.origin}/meeting-recap/${encodeURIComponent(meetingId)}?popout=1`, `bc-recap-${meetingId}`, "popup,width=720,height=820");
}

/** A new chat in a window of its own (T-451): the pop-out window opens on "New chat", and becomes the chat once it is started; the next one gets
 * another window. */
export function popOutNewChat(): void {
  window.open(`${window.location.origin}/chat?new=1&popout=1`, `bc-chat-new-${Date.now().toString(36)}`, "popup,width=520,height=760");
}

/** A window of its own is named after what it shows (T-935), so several can be told apart on the taskbar; the main window keeps "BlueChat". */
export function usePopOutTitle(name: string | null | undefined): void {
  useEffect(() => { if (name && isPopOutWindow()) document.title = name; }, [name]);
}
