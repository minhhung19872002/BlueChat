import { afterEach, describe, expect, it, vi } from "vitest";
import { request } from "./client";
import { onLeaving } from "./leaving";

vi.mock("../config", () => ({ config: () => ({ apiUrl: "" }) }));

afterEach(() => { window.dispatchEvent(new Event("pageshow")); vi.unstubAllGlobals(); });

describe("leaving the page (BUG-245)", () => {
  it("saves at once, with requests that outlive the page, and not after the box is gone", async () => {
    const fetched = vi.fn().mockImplementation(async () => new Response(JSON.stringify({ success: true, data: {} })));
    vi.stubGlobal("fetch", fetched);
    await request("GET", "/x");
    expect(fetched.mock.lastCall![1].keepalive).toBeUndefined();
    const save = vi.fn(() => { void request("PUT", "/draft", { text: "half" }); });
    const stop = onLeaving(save);
    window.dispatchEvent(new Event("pagehide"));
    expect(save).toHaveBeenCalledTimes(1);
    expect(fetched.mock.lastCall![1]).toMatchObject({ method: "PUT", keepalive: true });
    stop();
    window.dispatchEvent(new Event("pageshow"));
    window.dispatchEvent(new Event("pagehide"));
    expect(save).toHaveBeenCalledTimes(1);
  });
});
