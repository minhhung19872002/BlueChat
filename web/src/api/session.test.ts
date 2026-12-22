import { afterEach, describe, expect, it, vi } from "vitest";
import { currentUser, SessionRefused } from "./session";

afterEach(() => vi.unstubAllGlobals());

describe("who is signed in", () => {
  it("says why the API refused a locked person (BUG-158)", async () => {
    vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response(JSON.stringify({ code: "user_locked", title: "Your account is locked." }), { status: 403 }))));
    const refused = await currentUser().catch((e: unknown) => e);
    expect(refused).toBeInstanceOf(SessionRefused);
    expect((refused as SessionRefused).title).toBe("Your account is locked.");
  });

  it("gives no reason for a failure without one", async () => {
    vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("oops", { status: 502 }))));
    expect(((await currentUser().catch((e: unknown) => e)) as SessionRefused).title).toBe("");
  });
});
