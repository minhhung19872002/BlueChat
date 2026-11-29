/**
 * Orders this tab's draft saves and sends for the server without comparing clocks: one random device id per tab and a
 * counter that only grows. The server ignores a save from this device that is not newer than the last save or send.
 */
export const DRAFT_DEVICE = crypto.randomUUID();

let counter = 0;

export function nextDraftRevision(): number {
  counter += 1;
  return counter;
}
