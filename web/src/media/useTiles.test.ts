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

  it("makes one offer at a time: what is wanted meanwhile goes out after the answer (BUG-275)", async () => {
    const sent: Record<string, unknown>[] = [];
    let offers = 0;
    const pc = { signalingState: "stable", localDescription: { sdp: "v=0" }, addTransceiver: vi.fn(), getTransceivers: () => [], restartIce: vi.fn(),
      createOffer: vi.fn(() => Promise.resolve({ type: "offer", sdp: `offer ${++offers}` })), remoteDescription: null,
      setLocalDescription: vi.fn((d: { sdp: string }) => { pc.localDescription = d; pc.signalingState = "have-local-offer"; return Promise.resolve(); }),
      setRemoteDescription: vi.fn(() => { pc.signalingState = "stable"; return Promise.resolve(); }) };
    const connection = Object.create(CallConnection.prototype) as CallConnection;
    Object.assign(connection, { pc, tiles: 4, view: null, slotsOpened: true, snapshot: { participants: [], sharing: [] }, update: () => undefined,
      ws: { readyState: WebSocket.OPEN, send: (text: string) => sent.push(JSON.parse(text) as Record<string, unknown>) } });
    const made = () => sent.filter((m) => m.type === "offer").map((m) => m.sdp);
    const answer = () => (connection as unknown as { onSignal(m: Record<string, unknown>): Promise<void> }).onSignal({ type: "answer", sdp: "v=0" });
    await Promise.all([connection.useTiles(slotsFor(9)), connection.useTiles(slotsFor(16))]);
    expect(pc.addTransceiver).toHaveBeenCalledTimes(13);
    expect(made()).toEqual(["offer 1"]);
    await answer();
    expect(made()).toEqual(["offer 1", "offer 2"]);
    await answer();
    expect(made()).toHaveLength(2);
    // An answer to an offer taken back is not applied.
    await answer();
    expect(pc.setRemoteDescription).toHaveBeenCalledTimes(2);
  });

  it("gives up the slots of a refused offer, so a later offer is not refused for them (BUG-275)", async () => {
    const section = (mid: string | null, direction: string) => ({ mid, direction, stop: vi.fn(), receiver: { track: { kind: "video" } } });
    const all = [section("3", "sendrecv"), section("4", "recvonly"), section(null, "recvonly"), section(null, "recvonly")];
    const connection = Object.create(CallConnection.prototype) as CallConnection;
    Object.assign(connection, { pc: { signalingState: "have-local-offer", remoteDescription: {}, setLocalDescription: vi.fn(() => Promise.resolve()), getTransceivers: () => all },
      tiles: 6, offering: true, view: null, snapshot: { participants: [], sharing: [] }, update: () => undefined });
    await (connection as unknown as { onSignal(m: Record<string, unknown>): Promise<void> }).onSignal({ type: "error", code: "bad_message" });
    expect(all.map((t) => t.stop.mock.calls.length)).toEqual([0, 0, 1, 1]);
    expect(connection).toMatchObject({ tiles: 4, offering: false });
  });
});
