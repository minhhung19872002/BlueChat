import { describe, expect, it } from "vitest";
import { clearBytes, decryptFrame, E2eeSession, encryptFrame, securityCode } from "./e2ee";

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
    expect(bytes.length).toBe(12 + 16 + 12 + 1);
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
});
