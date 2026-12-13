import { describe, expect, it, vi } from "vitest";
import { CallConnection, slotsFor } from "./callConnection";

describe("more video slots for a bigger grid (T-375)", () => {
  it("adds receive-only sections and offers again, only when growing", async () => {
    const sent: Record<string, unknown>[] = [];
    const addTransceiver = vi.fn();
    const pc = { localDescription: { sdp: "v=0" }, addTransceiver, createOffer: vi.fn(() => Promise.resolve({ type: "offer", sdp: "v=0 offer" })),
      setLocalDescription: vi.fn(function (this: { localDescription: { sdp: string } }, d: { sdp: string }) { pc.localDescription = d; return Promise.resolve(); }) };
    const connection = Object.create(CallConnection.prototype) as CallConnection;
    Object.assign(connection, { pc, tiles: 4, view: null, screenTransceiver: { mid: "5" }, snapshot: { participants: [], sharing: [] },
      ws: { readyState: WebSocket.OPEN, send: (text: string) => sent.push(JSON.parse(text) as Record<string, unknown>) } });
    await connection.useTiles(slotsFor(9));
    expect(addTransceiver).toHaveBeenCalledTimes(6);
    expect(addTransceiver).toHaveBeenCalledWith("video", { direction: "recvonly" });
    expect(sent[0]).toMatchObject({ type: "offer", sdp: "v=0 offer", screen: "5" });
    expect(sent.at(-1)).toMatchObject({ type: "watch" });
    sent.length = 0;
    await connection.useTiles(slotsFor(4));
    expect(addTransceiver).toHaveBeenCalledTimes(6);
    expect(sent).toHaveLength(0);
  });

  it("takes back an offer the node refused, so the next one can go", async () => {
    const setLocalDescription = vi.fn(() => Promise.resolve());
    const connection = Object.create(CallConnection.prototype) as CallConnection;
    const updates: unknown[] = [];
    Object.assign(connection, { pc: { signalingState: "have-local-offer", setLocalDescription }, update: (u: unknown) => updates.push(u) });
    await (connection as unknown as { onSignal(m: Record<string, unknown>): Promise<void> }).onSignal({ type: "error", code: "bad_message" });
    expect(setLocalDescription).toHaveBeenCalledWith({ type: "rollback" });
    expect(updates).toEqual([{ error: "bad_message" }]);
  });
});
