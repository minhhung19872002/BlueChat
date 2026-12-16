/**
 * Tells the server I opened a file (T-708) — viewed, played, opened or downloaded — so it heads my recently opened files when
 * attaching. Best effort: a failure changes nothing for the person.
 */
export function markFileOpened(fileId: string): void {
  void import("./client").then(({ api }) => api.markFileOpened(fileId)).catch(() => undefined);
}
