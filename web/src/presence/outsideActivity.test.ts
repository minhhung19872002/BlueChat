import { afterEach, describe, expect, it, vi } from "vitest";
import { outsideOn, outsideSupported, setOutside, watchOutside } from "./outsideActivity";

let answer: "granted" | "denied" = "granted";
const made: FakeDetector[] = [];
class FakeDetector extends EventTarget {
  static requestPermission = () => Promise.resolve(answer);
  userState = "active";
  screenState = "unlocked";
  start = vi.fn(() => Promise.resolve());
  constructor() { super(); made.push(this); }
  become(user: string, screen = "unlocked") { this.userState = user; this.screenState = screen; this.dispatchEvent(new Event("change")); }
}
const install = () => { (window as unknown as { IdleDetector?: unknown }).IdleDetector = FakeDetector; };
afterEach(() => { delete (window as unknown as { IdleDetector?: unknown }).IdleDetector; localStorage.clear(); made.length = 0; answer = "granted"; });

describe("activity outside BlueChat (T-894)", () => {
  it("is not offered where the browser cannot tell", async () => {
    const tell = vi.fn();
    watchOutside(1000, tell)();
    expect(outsideSupported()).toBe(false);
    expect(await setOutside(true)).toBe(false);
    expect(tell).toHaveBeenCalledWith(null);
  });

  it("stays off when the permission is refused", async () => {
    install();
    answer = "denied";
    expect(await setOutside(true)).toBe(false);
    expect(outsideOn()).toBe(false);
  });

  it("tells use, idleness and a locked screen once on, and nothing more once off", async () => {
    install();
    const tell = vi.fn();
    const stop = watchOutside(300_000, tell);
    expect(tell).toHaveBeenLastCalledWith(null);
    expect(await setOutside(true)).toBe(true);
    await vi.waitFor(() => expect(tell).toHaveBeenLastCalledWith(true));
    expect(made[0]!.start).toHaveBeenCalledWith(expect.objectContaining({ threshold: 300_000 }));
    made[0]!.become("idle");
    expect(tell).toHaveBeenLastCalledWith(false);
    made[0]!.become("active", "locked");
    expect(tell).toHaveBeenLastCalledWith(false);
    await setOutside(false);
    expect(tell).toHaveBeenLastCalledWith(null);
    made[0]!.become("active");
    expect(tell).toHaveBeenLastCalledWith(null);
    stop();
  });
});
