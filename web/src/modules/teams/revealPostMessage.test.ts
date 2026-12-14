import { afterEach, describe, expect, it, vi } from "vitest";
import { revealPostMessage } from "./ChannelPosts";

afterEach(() => { vi.useRealTimers(); document.body.innerHTML = ""; });

describe("opening a link to a reply (T-440, T-445)", () => {
  it("waits for the reply to be drawn, then brings it into view and focuses it", () => {
    vi.useFakeTimers();
    revealPostMessage("r1");
    vi.advanceTimersByTime(300);
    const reply = document.createElement("div");
    reply.id = "bc-post-msg-r1";
    reply.tabIndex = 0;
    reply.scrollIntoView = vi.fn();
    document.body.append(reply);
    vi.advanceTimersByTime(100);
    expect(reply.scrollIntoView).toHaveBeenCalledWith({ block: "center" });
    expect(document.activeElement).toBe(reply);
  });

  it("gives up after its tries, and can be stopped", () => {
    vi.useFakeTimers();
    const spy = vi.spyOn(document, "getElementById");
    revealPostMessage("gone", 3);
    vi.advanceTimersByTime(1000);
    expect(spy).toHaveBeenCalledTimes(3);
    spy.mockClear();
    const stop = revealPostMessage("gone");
    stop();
    vi.advanceTimersByTime(1000);
    expect(spy).toHaveBeenCalledTimes(1);
  });
});
