import { renderHook } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { CallInfo } from "../api/calls";

const { playChime } = vi.hoisted(() => ({ playChime: vi.fn() }));
vi.mock("../notify/chime", () => ({ playChime }));
const { useLobbyChime, useDelegateJoinTone } = await import("./CallView");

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

  it("sounds when a delegate joins a call whose delegator asked for it (T-534)", () => {
    const withDelegates = (joined: string[], announce: boolean): CallInfo => ({ announceDelegates: announce,
      participants: [{ userId: "boss", response: 1 }, ...joined.map((userId) => ({ userId, response: 1, onBehalfOfName: "Boss" }))] }) as unknown as CallInfo;
    playChime.mockClear();
    const { rerender } = renderHook(({ c }) => useDelegateJoinTone(c), { initialProps: { c: withDelegates([], true) } });
    rerender({ c: withDelegates(["d1"], true) });
    expect(playChime).toHaveBeenCalledTimes(1);
    rerender({ c: withDelegates(["d1", "d2"], false) });
    expect(playChime).toHaveBeenCalledTimes(1);
  });
});
