import { useEffect, useState } from "react";
import { presenceApi, type Presence } from "../api/presence";
import { onEvent } from "../realtime/gateway";

/** How often watched people are asked for again: the server tells of changes only for a couple of minutes per request,
 * and a closed device just stops beating, which nobody is told of. */
const REFRESH_MS = 60_000;
const MAX_IDS = 200;

const known = new Map<string, Presence>();
const watched = new Map<string, number>();
/** People just come into view: what was known of them may be from long ago, when nobody here was watching them. */
const fresh = new Set<string>();
const listeners = new Set<() => void>();
let timer: number | null = null;
let queued: number | null = null;
let unsubscribe: (() => void) | null = null;

function notify() { listeners.forEach((listener) => listener()); }

async function refresh(ids: string[]) {
  for (let start = 0; start < ids.length; start += MAX_IDS) {
    try {
      for (const presence of await presenceApi.get(ids.slice(start, start + MAX_IDS))) known.set(presence.userId, presence);
    } catch {
      // Presence is a hint: an error leaves the last known value.
    }
  }
  notify();
}

function start() {
  unsubscribe ??= onEvent((event) => {
    // Someone came into or left a call or meeting: ask again (the server works out what each watcher sees).
    if (event.type === "presence.stale") {
      const userId = (event.payload as { userId?: string } | null)?.userId;
      if (userId) void refresh([userId]);
      return;
    }
    if (event.type !== "presence.changed") return;
    const presence = event.payload as Presence;
    known.set(presence.userId, presence);
    notify();
  });
  if (timer === null) window.addEventListener("bc:connected", () => { void refresh([...watched.keys()]); }); // changes missed while not connected (BUG-180)
  timer ??= window.setInterval(() => { void refresh([...watched.keys()]); }, REFRESH_MS);
}

/** Watches people while a component shows them; new ones are fetched together a moment later. */
export function watchPresence(ids: string[]): () => void {
  start();
  ids.forEach((id) => {
    if (!watched.has(id)) fresh.add(id);
    watched.set(id, (watched.get(id) ?? 0) + 1);
  });
  queued ??= window.setTimeout(() => {
    queued = null;
    const ask = [...fresh].filter((id) => watched.has(id));
    fresh.clear();
    void refresh(ask);
  }, 50);
  return () => ids.forEach((id) => {
    const count = (watched.get(id) ?? 1) - 1;
    if (count <= 0) watched.delete(id); else watched.set(id, count);
  });
}

export function usePresence(userId: string | null | undefined): Presence | null {
  const [, setVersion] = useState(0);
  useEffect(() => {
    if (!userId) return;
    const listener = () => setVersion((value) => value + 1);
    listeners.add(listener);
    const stop = watchPresence([userId]);
    return () => { listeners.delete(listener); stop(); };
  }, [userId]);
  return userId ? known.get(userId) ?? null : null;
}

/** The caller's own presence after they change it (the server's answer). */
export function rememberPresence(presence: Presence) {
  known.set(presence.userId, presence);
  notify();
}

/** Hears every presence the store learns (T-360); returns a function that stops. */
export function onPresence(listener: () => void): () => void {
  listeners.add(listener);
  return () => { listeners.delete(listener); };
}

export function knownPresence(userId: string): Presence | null {
  return known.get(userId) ?? null;
}
