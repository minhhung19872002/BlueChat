import { renderHook } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { CallInfo } from "../api/calls";

const { playChime } = vi.hoisted(() => ({ playChime: vi.fn() }));
vi.mock("../notify/chime", () => ({ playChime }));
const { useLobbyChime } = await import("./CallView");

const call = (lobby: string[]): CallInfo => ({ participants: lobby.map((userId) => ({ userId, response: 4 })) }) as unknown as CallInfo;

describe("lobby chime", () => {
  it("sounds for someone new waiting, not for those already there, and only for those who let people in", () => {
    const { rerender } = renderHook(({ c, admits }) => useLobbyChime(c, admits), { initialProps: { c: call(["a"]), admits: true } });
    expect(playChime).not.toHaveBeenCalled();
    rerender({ c: call(["a", "b"]), admits: true });
    expect(playChime).toHaveBeenCalledTimes(1);
    rerender({ c: call(["b"]), admits: true });
    expect(playChime).toHaveBeenCalledTimes(1);
    rerender({ c: call(["b", "c"]), admits: false });
    expect(playChime).toHaveBeenCalledTimes(1);
  });
});
