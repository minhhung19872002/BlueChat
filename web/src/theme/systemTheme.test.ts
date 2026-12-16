import { act, renderHook } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { resolveTheme, useResolvedTheme } from "./systemTheme";

/** A stand-in for the browser's media queries: which match, and their change listeners. */
function stubSystem(matching: Set<string>) {
  const listeners = new Set<() => void>();
  vi.stubGlobal("matchMedia", (query: string) => ({
    get matches() { return matching.has(query); },
    addEventListener: (_: string, f: () => void) => listeners.add(f),
    removeEventListener: (_: string, f: () => void) => listeners.delete(f),
  }));
  return () => listeners.forEach((f) => f());
}

afterEach(() => vi.unstubAllGlobals());

describe("following the system theme (T-729)", () => {
  it("keeps an explicit choice and reads the system's contrast, then its dark mode", () => {
    stubSystem(new Set(["(prefers-color-scheme: dark)"]));
    expect(resolveTheme("light")).toBe("light");
    expect(resolveTheme("system")).toBe("dark");
    stubSystem(new Set(["(prefers-color-scheme: dark)", "(forced-colors: active)"]));
    expect(resolveTheme("system")).toBe("contrast");
    stubSystem(new Set());
    expect(resolveTheme("system")).toBe("light");
  });

  it("changes with the system while the app is open", () => {
    const matching = new Set<string>();
    const fire = stubSystem(matching);
    const { result } = renderHook(() => useResolvedTheme("system"));
    expect(result.current).toBe("light");
    matching.add("(prefers-color-scheme: dark)");
    act(() => fire());
    expect(result.current).toBe("dark");
  });
});
