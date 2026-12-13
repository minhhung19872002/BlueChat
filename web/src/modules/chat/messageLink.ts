/** A link that opens a chat at one of its messages (T-354): the same form the activity feed uses. */
export function messageLink(chatId: string, sequence: number, messageId: string): string {
  return `${window.location.origin}/chat?c=${encodeURIComponent(chatId)}&s=${sequence}&m=${encodeURIComponent(messageId)}`;
}
