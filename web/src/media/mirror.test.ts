import { act, renderHook } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { useMirror } from "./mirror";

afterEach(() => localStorage.removeItem("bc.call.mirror"));

describe("mirror my video (T-356)", () => {
  it("is on by default and remembers being turned off", () => {
    const first = renderHook(() => useMirror());
    expect(first.result.current[0]).toBe(true);
    act(() => first.result.current[1](false));
    expect(first.result.current[0]).toBe(false);
    expect(renderHook(() => useMirror()).result.current[0]).toBe(false);
  });
});
