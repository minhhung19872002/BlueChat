import { afterEach, describe, expect, it, vi } from "vitest";
import { CallConnection, RTT_GAP_MS } from "./callConnection";

afterEach(() => vi.useRealTimers());

/** The media node leaves out what comes less than this long after the last piece (CallRoom.cs). */
const NODE_GAP_MS = 50;

function typing() {
  vi.useFakeTimers();
  const shown: string[] = [];
  const sent: { text: string; done: boolean }[] = [];
  let last = -Infinity;
  const connection = Object.create(CallConnection.prototype) as CallConnection;
  Object.assign(connection, { snapshot: { rttFeed: [] }, listeners: new Set(), ws: { readyState: WebSocket.OPEN, send: (text: string) => {
    const message = JSON.parse(text) as { text: string; done: boolean };
    sent.push(message);
    if (!message.done && Date.now() - last < NODE_GAP_MS) return;
    last = Date.now();
    shown.push(message.text);
  } } });
  return { connection, shown, sent };
}

describe("sending real-time text (BUG-299)", () => {
  it("lets the others see the last letters of fast typing without waiting for me to stop", () => {
    const { connection, shown, sent } = typing();
    for (const text of ["X", "Xi", "Xin", "Xinh"]) { connection.typeRtt(text, false); vi.advanceTimersByTime(30); }
    vi.advanceTimersByTime(RTT_GAP_MS);
    expect(shown.at(-1)).toBe("Xinh");
    expect(sent.every((m) => !m.done)).toBe(true);
  });

  it("sends a slow letter at once, and nothing after the message was finished", () => {
    const { connection, shown, sent } = typing();
    connection.typeRtt("O", false);
    expect(shown).toEqual(["O"]);
    connection.typeRtt("OK", false);
    connection.typeRtt("OK", true);
    vi.advanceTimersByTime(1000);
    expect(sent.at(-1)).toMatchObject({ text: "OK", done: true });
  });
});
