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

const connected = () => connectedHandlers.forEach((h) => h());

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
  connection = new HubConnectionBuilder()
    .withUrl(`${config().gatewayUrl}/hubs/events`, { headers: sessionHeaders(), withCredentials: true })
    .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
    .configureLogging(LogLevel.Warning)
    .build();
  connection.on("event", dispatch);
  connection.onreconnected(connected);
  try {
    await connection.start();
    connected();
  } catch {
    // The Gateway may be restarting; retry in the background without blocking the UI.
    window.setTimeout(() => void connectGateway(), 5000);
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
