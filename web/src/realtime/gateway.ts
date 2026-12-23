import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from "@microsoft/signalr";
import { sessionHeaders } from "../auth/auth";
import { config } from "../config";
import type { UserEvent } from "../api/types";

// One SignalR connection per tab to the Gateway (spec §2: events, presence, typing). Events carry an id; a reconnect
// can deliver one twice, so handlers see each id once.
type Handler = (e: UserEvent) => void;

let connection: HubConnection | null = null;
const handlers = new Set<Handler>();
const connectedHandlers = new Set<() => void>();
const seen: string[] = [];
const seenSet = new Set<string>();
const SeenLimit = 500;

/**
 * Called each time the connection comes up (first start and every reconnect): events sent while it was down are not
 * replayed, so state that matters at once (a call ringing now) is fetched again.
 */
export function onConnected(handler: () => void): () => void {
  connectedHandlers.add(handler);
  return () => connectedHandlers.delete(handler);
}

/** Told on the window as the connection goes and comes, for views that only read again what they show (BUG-179). */
export const CONNECTED = "bc:connected";
export const DISCONNECTED = "bc:disconnected";

const connected = () => { connectedHandlers.forEach((h) => h()); window.dispatchEvent(new Event(CONNECTED)); };

// Tried again for as long as the page is open: a laptop wakes after hours. The wait varies, so that a restarted Gateway is not met by
// everyone at once.
const retryPolicy = {
  nextRetryDelayInMilliseconds: ({ previousRetryCount }: { previousRetryCount: number }) =>
    previousRetryCount === 0 ? 0 : Math.min(2000 * previousRetryCount, 10_000) + Math.random() * 3000,
};

export function onEvent(handler: Handler): () => void {
  handlers.add(handler);
  return () => handlers.delete(handler);
}

function dispatch(e: UserEvent): void {
  if (seenSet.has(e.id)) return;
  seenSet.add(e.id);
  seen.push(e.id);
  if (seen.length > SeenLimit) seenSet.delete(seen.shift()!);
  for (const h of handlers) h(e);
}

export async function connectGateway(): Promise<void> {
  if (connection && connection.state !== HubConnectionState.Disconnected) return;
  const own = connection = new HubConnectionBuilder()
    .withUrl(`${config().gatewayUrl}/hubs/events`, { headers: sessionHeaders(), withCredentials: true })
    .withAutomaticReconnect(retryPolicy)
    .configureLogging(LogLevel.Warning)
    .build();
  connection.on("event", dispatch);
  connection.onreconnected(connected);
  connection.onreconnecting(() => { window.dispatchEvent(new Event(DISCONNECTED)); });
  // Closed for good by the server, not by signing out: start over.
  connection.onclose(() => {
    if (connection !== own) return;
    window.dispatchEvent(new Event(DISCONNECTED));
    window.setTimeout(() => { if (connection === own) void connectGateway(); }, 5000);
  });
  try {
    await connection.start();
    connected();
  } catch {
    // The Gateway may be restarting; retry in the background without blocking the UI.
    if (connection !== own) return; // signed out meanwhile
    window.dispatchEvent(new Event(DISCONNECTED));
    window.setTimeout(() => { if (connection === own) void connectGateway(); }, 5000);
  }
}

export async function disconnectGateway(): Promise<void> {
  const c = connection;
  connection = null;
  if (c) await c.stop();
}

/** For tests: whether the connection is up. */
export function gatewayState(): string {
  return connection?.state ?? HubConnectionState.Disconnected;
}
