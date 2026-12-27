import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { name?: string; time?: string }) => values ? `${key} ${values.name ?? values.time}` : key }) }));
const { index, part } = vi.hoisted(() => ({ index: vi.fn(), part: vi.fn() }));
vi.mock("../api/rewind", () => ({ rewindApi: { index: (...a: unknown[]) => index(...a), part: (...a: unknown[]) => part(...a) } }));
const { RewindBar, RewindPlayer, REWIND_POLL_MS, keptUntil, namedAt, partAt, useRewind } = await import("./Rewind");

const parts = [{ number: 0, startMs: 0, durationMs: 20_000 }, { number: 2, startMs: 40_000, durationMs: 20_000 }];
const loaded = (events: { atMs: number; type: string; participants?: string[] }[]) => ({ urls: new Map([["c.webm", "blob:c"], ["s.webm", "blob:s"], ["a.webm", "blob:a"]]), manifest: { events, streams: [
  { id: "camera-ann", kind: "camera", participant: "ann", file: "c.webm", offsetMs: 0, durationMs: 20_000 },
  { id: "screen-ann", kind: "screen", participant: "ann", file: "s.webm", offsetMs: 0, durationMs: 20_000 },
  { id: "audio-ann", kind: "audio", participant: "ann", file: "a.webm", offsetMs: 0, durationMs: 20_000 }] } });

beforeEach(() => {
  vi.spyOn(HTMLMediaElement.prototype, "play").mockResolvedValue();
  vi.spyOn(HTMLMediaElement.prototype, "pause").mockReturnValue();
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => { cleanup(); index.mockReset(); part.mockReset(); vi.restoreAllMocks(); vi.useRealTimers(); });

describe("rewinding a live town hall (T-1020)", () => {
  it("finds the part of a time, passes over one that was not kept, and knows where the kept event ends", () => {
    expect(partAt(parts, 5_000)?.number).toBe(0);
    expect(partAt(parts, 25_000)?.number).toBe(2);
    expect(partAt(parts, 60_000)).toBeNull();
    expect(keptUntil(parts)).toBe(60_000);
    expect(keptUntil([])).toBe(0);
    const events = [{ atMs: 0, type: "stage", participants: ["ann"] }, { atMs: 900, type: "stage", participants: [] }];
    expect(namedAt(events, "stage", 500)).toEqual(["ann"]);
    expect(namedAt(events, "stage", 1_000)).toEqual([]);
    expect(namedAt(events, "screens", 1_000)).toEqual([]);
  });

  it("asks what is kept again and again, and has nothing without a recorder", async () => {
    vi.useFakeTimers();
    index.mockResolvedValueOnce({ available: false, startedAt: null, parts: [] }).mockResolvedValue({ available: true, startedAt: "", parts });
    const Shown = () => <p>{useRewind("call-1", "code-1", true)?.length ?? "none"}</p>;
    render(<Shown />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(screen.getByText("none")).toBeTruthy();
    await act(async () => { await vi.advanceTimersByTimeAsync(REWIND_POLL_MS); });
    expect(screen.getByText("2")).toBeTruthy();
    expect(index).toHaveBeenLastCalledWith("call-1", "code-1");
  });

  it("goes to a moment, to the beginning and back to live from the bar", () => {
    const seek = vi.fn(), live = vi.fn();
    const Bar = () => {
      const [at, setAt] = useState<number | null>(null);
      return <RewindBar parts={parts} at={at} playing onSeek={(ms) => { seek(ms); setAt(ms); }} onPlaying={() => undefined} onLive={() => { live(); setAt(null); }} />;
    };
    render(<Bar />);
    const slider = () => screen.getByRole<HTMLInputElement>("slider", { name: "townHall.rewindPosition" });
    expect([slider().value, slider().getAttribute("aria-valuetext")]).toEqual(["60000", "townHall.liveNow"]);
    fireEvent.click(screen.getByRole("button", { name: "townHall.fromStart" }));
    expect(seek).toHaveBeenLastCalledWith(0);
    fireEvent.change(slider(), { target: { value: "30000" } });
    expect(seek).toHaveBeenLastCalledWith(30_000);
    expect(slider().getAttribute("aria-valuetext")).toBe("townHall.behind 0:30");
    fireEvent.click(screen.getByRole("button", { name: "townHall.watchLive" }));
    expect(live).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole("button", { name: "townHall.fromStart" }));
    fireEvent.change(slider(), { target: { value: "60000" } });
    expect(live).toHaveBeenCalledTimes(2);
  });

  it("shows only who was on screen then, at the right moment of each file, and fetches the next part beforehand", async () => {
    part.mockResolvedValue(loaded([{ atMs: 0, type: "stage", participants: ["ann"] }, { atMs: 0, type: "screens", participants: [] }]));
    const { container } = render(<RewindPlayer callId="call-1" guestCode={null} parts={parts} at={7_000} playing={false} nameOf={() => "Ann"} onTime={() => undefined} onEnd={() => undefined} />);
    await act(async () => { await Promise.resolve(); });
    expect(part.mock.calls.map((c) => c[2])).toEqual([0, 2]);
    const camera = container.querySelector<HTMLVideoElement>('[data-stream="camera-ann"]')!;
    expect([camera.getAttribute("src"), camera.closest("figure")!.hidden, camera.currentTime]).toEqual(["blob:c", false, 7]);
    expect(container.querySelector('[data-stream="screen-ann"]')!.closest("figure")!.hidden).toBe(true);
    expect(container.querySelector("audio")!.getAttribute("src")).toBe("blob:a");
  });

  it("goes back to live once everything kept was seen", () => {
    const end = vi.fn();
    render(<RewindPlayer callId="call-1" guestCode={null} parts={parts} at={60_000} playing nameOf={() => "Ann"} onTime={() => undefined} onEnd={end} />);
    expect(end).toHaveBeenCalled();
  });
});
