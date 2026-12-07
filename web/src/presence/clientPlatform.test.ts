import { describe, expect, it } from "vitest";
import { clientPlatform } from "./PresenceHeartbeat";

const nav = (userAgent: string, maxTouchPoints = 0) => ({ userAgent, maxTouchPoints });

describe("the kind of client in heartbeats (device usage, T-241)", () => {
  it("tells the Windows app, phones and browsers apart", () => {
    expect(clientPlatform(nav("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Edg/131.0"), {})).toBe("windows");
    expect(clientPlatform(nav("Mozilla/5.0 (Linux; Android 14; Pixel 8) Chrome/131.0 Mobile"), undefined)).toBe("android");
    expect(clientPlatform(nav("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)"), undefined)).toBe("ios");
    expect(clientPlatform(nav("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Safari/605.1.15", 5), undefined)).toBe("ios");
    expect(clientPlatform(nav("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Safari/605.1.15"), undefined)).toBe("web");
    expect(clientPlatform(nav("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Firefox/133.0"), undefined)).toBe("web");
  });
});
