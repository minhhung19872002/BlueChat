import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

interface Fake { state: string; retry?: { nextRetryDelayInMilliseconds: (c: { previousRetryCount: number }) => number | null }; close?: () => void; start: () => Promise<void>; stop: () => Promise<void> }
const { made, answers } = vi.hoisted(() => ({ made: [] as Fake[], answers: [] as boolean[] }));
vi.mock("@microsoft/signalr", () => ({
  HubConnectionState: { Disconnected: "Disconnected", Connected: "Connected" }, LogLevel: { Warning: 3 },
  HubConnectionBuilder: class {
    private retry: Fake["retry"];
    withUrl() { return this; }
    configureLogging() { return this; }
    withAutomaticReconnect(retry: Fake["retry"]) { this.retry = retry; return this; }
    build() {
      const fake: Fake & Record<string, unknown> = {
        state: "Disconnected", retry: this.retry, on: () => undefined, onreconnected: () => undefined, onreconnecting: () => undefined,
        onclose: (handler: () => void) => { fake.close = () => { fake.state = "Disconnected"; handler(); }; },
        start: async () => { if (answers.shift() === false) throw new Error("down"); fake.state = "Connected"; },
        stop: async () => { fake.close?.(); },
      };
      made.push(fake);
      return fake;
    }
  },
}));
vi.mock("../auth/auth", () => ({ sessionHeaders: () => ({}) }));
vi.mock("../config", () => ({ config: () => ({ gatewayUrl: "" }) }));
const { connectGateway, disconnectGateway, gatewayState } = await import("./gateway");

describe("the realtime connection (BUG-179)", () => {
  beforeEach(() => { vi.useFakeTimers(); made.length = 0; answers.length = 0; });
  afterEach(async () => { await disconnectGateway(); vi.useRealTimers(); });

  it("never gives up reconnecting, at most some seconds apart", async () => {
    await connectGateway();
    const next = made[0]!.retry!.nextRetryDelayInMilliseconds;
    expect(next({ previousRetryCount: 0 })).toBe(0);
    for (const previousRetryCount of [1, 5, 50, 5000]) expect(next({ previousRetryCount })).toBeLessThanOrEqual(13_000);
  });

  it("starts over when the server closed it or the first try failed, but not after signing out", async () => {
    answers.push(false);
    await connectGateway();
    expect(gatewayState()).toBe("Disconnected");
    await vi.advanceTimersByTimeAsync(5_000);
    expect(gatewayState()).toBe("Connected");
    made.at(-1)!.close!();
    await vi.advanceTimersByTimeAsync(5_000);
    expect(gatewayState()).toBe("Connected");
    const count = made.length;
    await disconnectGateway();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(made).toHaveLength(count);
  });
});
