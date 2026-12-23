import { afterEach, describe, expect, it, vi } from "vitest";
import { withMessageId } from "./messageId";

describe("withMessageId", () => {
  afterEach(() => { vi.useRealTimers(); });

  it("keeps the id for a second try of the same message only (BUG-174)", async () => {
    const lost = (ids: string[]) => (id: string) => { ids.push(id); return Promise.reject(new Error("offline")); };
    const kept = (ids: string[]) => (id: string) => { ids.push(id); return Promise.resolve(id); };
    const ids: string[] = [];
    await expect(withMessageId(["chat", "hello"], lost(ids))).rejects.toThrow("offline");
    await withMessageId(["chat", "other words"], kept(ids));
    await withMessageId(["chat", "hello"], kept(ids));
    await withMessageId(["chat", "hello"], kept(ids)); // said again on purpose
    expect(ids[2]).toBe(ids[0]);
    expect(new Set(ids).size).toBe(3);
  });

  it("takes the same words much later for a new message", async () => {
    vi.useFakeTimers();
    const ids: string[] = [];
    await withMessageId(["chat", "ok"], (id) => { ids.push(id); return Promise.reject(new Error("offline")); }).catch(() => undefined);
    vi.advanceTimersByTime(10 * 60_000);
    await withMessageId(["chat", "ok"], (id) => { ids.push(id); return Promise.resolve(); });
    expect(ids[1]).not.toBe(ids[0]);
  });
});
