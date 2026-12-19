import { afterEach, describe, expect, it, vi } from "vitest";
import { isPopOutWindow, popOut, popOutChannelPost } from "./popOut";

afterEach(() => vi.restoreAllMocks());

describe("pop-out chat window (T-351)", () => {
  it("opens the chat alone in a named window of its own, marked as a pop-out", () => {
    const open = vi.spyOn(window, "open").mockReturnValue(null);
    popOut("c 1");
    expect(open).toHaveBeenCalledWith(`${window.location.origin}/chat?c=c%201&popout=1`, "bc-chat-c 1", "popup,width=520,height=760");
  });

  it("opens a channel conversation in a window of its own (T-752)", () => {
    const open = vi.spyOn(window, "open").mockReturnValue(null);
    popOutChannelPost("t1", "c1", "p 1");
    expect(open).toHaveBeenCalledWith(`${window.location.origin}/teams?team=t1&channel=c1&post=p%201&popout=1`, "bc-post-p 1", "popup,width=640,height=800");
  });

  it("knows a pop-out window by its address", () => {
    expect(isPopOutWindow("?c=1&popout=1")).toBe(true);
    expect(isPopOutWindow("?c=1")).toBe(false);
  });
});
