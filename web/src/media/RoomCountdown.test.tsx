import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { countdownText, RoomCountdown } from "./RoomCountdown";

afterEach(() => { cleanup(); vi.useRealTimers(); });

describe("breakout room countdown", () => {
  it("formats the time left", () => {
    expect(countdownText(725)).toBe("12:05");
    expect(countdownText(3723)).toBe("1:02:03");
    expect(countdownText(-4)).toBe("0:00");
  });

  it("counts down every second and marks the last minute", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-12-06T10:00:00Z"));
    render(<RoomCountdown closesAt="2026-12-06T10:01:02Z" />);
    expect(screen.getByRole("timer").textContent).toBe("Room closes in 1:02");
    act(() => { vi.advanceTimersByTime(3000); });
    expect(screen.getByRole("timer").textContent).toBe("Room closes in 0:59");
    expect(screen.getByRole("timer").className).toContain("is-ending");
  });
});
