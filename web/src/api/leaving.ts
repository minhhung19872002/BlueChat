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

let sending = 0;

declare global {
  interface Window {
    /** How many requests of a page going away are still on their way: the desktop app waits for them before it quits (BUG-375). */
    bcSaving?: () => number;
  }
}

/** Sends a request; from a page going away in a way that outlives it, and marked so that the server finishes it without the page. */
export async function send(url: string, init: RequestInit & { headers: Record<string, string> }, keepalive = leaving): Promise<Response> {
  if (!keepalive) return fetch(url, init);
  sending += 1;
  try {
    return await fetch(url, { ...init, keepalive: true, headers: { ...init.headers, "X-BlueChat-Leaving": "1" } });
  } finally { sending -= 1; }
}

if (typeof window !== "undefined") window.bcSaving = () => sending;
