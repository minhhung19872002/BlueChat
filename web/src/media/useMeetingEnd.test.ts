import { act, renderHook, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const list = vi.fn();
vi.mock("../api/meetings", () => ({ meetingsApi: { list: (...a: unknown[]) => list(...a) } }));
afterEach(() => vi.clearAllMocks());

const { useMeetingEnd } = await import("./useMeetingEnd");

describe("meeting ends soon (T-352)", () => {
  it("says the occurrence going on now ends soon from five minutes before its end, until dismissed", async () => {
    let now = new Date("2026-12-13T09:50:00Z").getTime();
    const clock = () => now;
    list.mockResolvedValue([
      { id: "m1", cancelled: false, startAt: "2026-12-12T09:00:00Z", endAt: "2026-12-12T10:00:00Z" },
      { id: "m1", cancelled: false, startAt: "2026-12-13T09:00:00Z", endAt: "2026-12-13T10:00:00Z" },
      { id: "other", cancelled: false, startAt: "2026-12-13T09:00:00Z", endAt: "2026-12-13T09:52:00Z" },
    ]);
    const { result, rerender } = renderHook(() => useMeetingEnd("m1", clock));
    await waitFor(() => expect(list).toHaveBeenCalled());
    expect(result.current.shown).toBe(false);

    now = new Date("2026-12-13T09:56:30Z").getTime();
    rerender();
    await waitFor(() => expect(result.current.shown).toBe(true));
    expect(result.current.minutes).toBe(4);
    act(() => result.current.dismiss());
    expect(result.current.shown).toBe(false);
  });

  it("gives nothing without a meeting", () => {
    const { result } = renderHook(() => useMeetingEnd(null));
    expect(result.current.shown).toBe(false);
    expect(list).not.toHaveBeenCalled();
  });
});
