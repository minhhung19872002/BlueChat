import { describe, expect, it } from "vitest";
import { clearBytes, decryptFrame, E2eeSession, encryptFrame, GroupKeys, securityCode, type KeyedCall } from "./e2ee";

describe("end-to-end encrypted calls (T-790)", () => {
  it("agrees the same key and security code on both sides", async () => {
    const ann = await E2eeSession.create("call-1");
    const bob = await E2eeSession.create("call-1");
    await ann.setPeer(bob.publicKey);
    await bob.setPeer(ann.publicKey);
    expect(ann.code).toMatch(/^\d{4} \d{4} \d{4} \d{4} \d{4}$/);
    expect(ann.code).toBe(bob.code);
    const frame = new Uint8Array([0x90, 0x01, 0x02, 9, 8, 7, 6, 5, 4, 3, 2, 1]).buffer;
    const sealed = await encryptFrame(ann.key!, frame, clearBytes("video", false));
    const bytes = new Uint8Array(sealed);
    expect([...bytes.subarray(0, 3)]).toEqual([0x90, 0x01, 0x02]); // the node still reads the VP8 header
    expect(bytes.length).toBe(12 + 16 + 12 + 2);
    expect([...new Uint8Array((await decryptFrame(bob.key!, sealed))!)]).toEqual([...new Uint8Array(frame)]);
  });

  it("refuses an altered frame or one under another key", async () => {
    const ann = await E2eeSession.create("call-1");
    const bob = await E2eeSession.create("call-1");
    const eve = await E2eeSession.create("call-1");
    await ann.setPeer(bob.publicKey);
    await eve.setPeer(bob.publicKey);
    const sealed = new Uint8Array(await encryptFrame(ann.key!, new Uint8Array([1, 2, 3, 4, 5]).buffer, 1));
    expect(await decryptFrame(eve.key!, sealed.buffer)).toBeNull();
    sealed[0] = 9; // the clear byte is bound to the ciphertext
    expect(await decryptFrame(ann.key!, sealed.buffer)).toBeNull();
    expect(await decryptFrame(ann.key!, new Uint8Array(4).buffer)).toBeNull();
  });

  it("gives the code whichever key is listed first, and another code for other keys", async () => {
    expect(await securityCode("a", "b")).toBe(await securityCode("b", "a"));
    expect(await securityCode("a", "b")).not.toBe(await securityCode("a", "c"));
  });

  it("hands a meeting's group key from the earliest in it to the others, and a new one when someone leaves (T-791)", async () => {
    const people = await Promise.all(["ann", "bob", "cy"].map(async (id) => ({ id, session: await E2eeSession.create("m-1") })));
    let call: KeyedCall = { e2eeEpoch: 0, e2eeLeader: null, participants: people.map((p, i) => ({ userId: p.id, response: 1,
      joinedAt: `2026-12-20T10:0${i}:00Z`, e2eeKey: p.session.publicKey, e2eeWrapped: null })) };
    // The API as a fake: it keeps the newest generation and each person's wrapped key.
    const publish = (from: string) => async (epoch: number, keys: { userId: string; wrapped: string }[]) => {
      if (epoch <= (call.e2eeEpoch ?? 0)) throw new Error("outdated");
      call = { e2eeEpoch: epoch, e2eeLeader: from, participants: call.participants.map((p) => ({ ...p, e2eeWrapped: keys.find((k) => k.userId === p.userId)?.wrapped ?? null })) };
    };
    const followers = people.map((p) => new GroupKeys(p.session, p.id, publish(p.id)));
    const round = async () => { for (const f of followers) await f.follow(call); for (const f of followers) await f.follow(call); };
    await round();
    expect(call.e2eeLeader).toBe("ann");
    expect(call.e2eeEpoch).toBe(1);
    const sealed = await encryptFrame(people[0]!.session.key!, new Uint8Array([7, 1, 2, 3]).buffer, 1, 1);
    for (const p of people.slice(1)) expect(await decryptFrame((e) => p.session.keys.get(e), sealed)).not.toBeNull();

    // Ann leaves: Bob, now the earliest, makes generation 2 for Cy only.
    call = { ...call, participants: call.participants.map((p) => (p.userId === "ann" ? { ...p, response: 3 } : p)) };
    await round();
    expect(call.e2eeLeader).toBe("bob");
    expect(call.e2eeEpoch).toBe(2);
    expect(call.participants.find((p) => p.userId === "ann")?.e2eeWrapped).toBeNull();
    expect(people[2]!.session.sendEpoch).toBe(2);
    const later = await encryptFrame(people[1]!.session.key!, new Uint8Array([7, 9, 9, 9]).buffer, 1, 2);
    expect(await decryptFrame((e) => people[2]!.session.keys.get(e), later)).not.toBeNull();
    expect(await decryptFrame((e) => people[0]!.session.keys.get(e), later)).toBeNull(); // Ann never got generation 2
  });
});
