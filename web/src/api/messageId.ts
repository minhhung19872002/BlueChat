/** How long a message that was not confirmed keeps its id: long enough to send it again, short enough that the same words later are new. */
const KEEP_MS = 5 * 60_000;
const unconfirmed = new Map<string, { id: string; at: number }>();

/**
 * Sends a message under an id that a second try of the same message keeps (BUG-174): when the first try did reach the server and only its
 * answer was lost, the server recognises the id and the message is not posted twice.
 */
export async function withMessageId<T>(message: unknown[], send: (clientMessageId: string) => Promise<T>): Promise<T> {
  const key = JSON.stringify(message);
  const earlier = unconfirmed.get(key);
  const entry = earlier && Date.now() - earlier.at < KEEP_MS ? earlier : { id: crypto.randomUUID(), at: Date.now() };
  unconfirmed.set(key, entry);
  const result = await send(entry.id);
  if (unconfirmed.get(key) === entry) unconfirmed.delete(key);
  return result;
}
