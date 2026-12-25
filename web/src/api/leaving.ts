// What is typed is saved after a pause; a page that closes or reloads within that pause saves it at once (BUG-245). A browser drops the
// requests of a page that goes away unless they are marked "keepalive", so requests made from then on are.

const savers = new Set<() => void>();
let leaving = false;

export const isLeaving = () => leaving;

/** Runs `save` when the page goes away; returns how to stop. React runs no clean-up then. */
export function onLeaving(save: () => void): () => void {
  savers.add(save);
  return () => { savers.delete(save); };
}

if (typeof window !== "undefined") {
  window.addEventListener("pagehide", () => { leaving = true; savers.forEach((save) => save()); });
  // Back from the browser's cache of pages.
  window.addEventListener("pageshow", () => { leaving = false; });
}
