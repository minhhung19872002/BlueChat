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
