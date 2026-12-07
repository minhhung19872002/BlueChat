import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("../auth/auth", () => ({ sessionHeaders: () => ({}) }));
vi.mock("../config", () => ({ config: () => ({ apiUrl: "" }) }));
const { callsApi, callSelf, rememberCallHost } = await import("./calls");
afterEach(() => { vi.unstubAllGlobals(); });

describe("calls of another organisation (T-239)", () => {
  it("goes through the host for a remembered call, and only for it", async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ data: {} }), { status: 200 }));
    vi.stubGlobal("fetch", fetch);
    const far = "11111111-1111-4111-8111-111111111111";
    const near = "22222222-2222-4222-8222-222222222222";
    rememberCallHost(far, "host-1", "stand-in-1");
    await callsApi.ticket(far);
    await callsApi.decline(far);
    await callsApi.ticket(near);
    const headers = fetch.mock.calls.map((c) => ((c as unknown[])[1] as RequestInit).headers as Record<string, string>);
    expect(headers[0]!["X-BlueChat-Host"]).toBe("host-1");
    expect(headers[1]!["X-BlueChat-Host"]).toBe("host-1");
    expect(headers[2]!["X-BlueChat-Host"]).toBeUndefined();
    expect(callSelf(far)).toBe("stand-in-1");
    expect(callSelf(near)).toBeUndefined();
  });
});
