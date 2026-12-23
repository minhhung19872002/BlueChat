import { renderHook } from "@testing-library/react";
import { StrictMode } from "react";
import { describe, expect, it } from "vitest";
import { useLinkParams } from "./deepLink";

describe("link params", () => {
  it("keeps the link under StrictMode and takes it off the address bar", () => {
    window.history.replaceState(null, "", "/chat?c=chat-1&s=7");
    const { result } = renderHook(() => useLinkParams(), { wrapper: StrictMode });
    expect(result.current?.get("c")).toBe("chat-1");
    expect(result.current?.get("s")).toBe("7");
    expect(window.location.search).toBe("");
    expect(window.location.pathname).toBe("/chat");
  });

  it("leaves the address of a window of its own, which a reload needs (BUG-169)", () => {
    window.history.replaceState(null, "", "/chat?c=chat-1&popout=1");
    const { result } = renderHook(() => useLinkParams(), { wrapper: StrictMode });
    expect(result.current?.get("c")).toBe("chat-1");
    expect(window.location.search).toBe("?c=chat-1&popout=1");
    window.history.replaceState(null, "", "/chat");
  });

  it("is null without a query", () => {
    window.history.replaceState(null, "", "/chat");
    const { result } = renderHook(() => useLinkParams(), { wrapper: StrictMode });
    expect(result.current).toBeNull();
  });
});
