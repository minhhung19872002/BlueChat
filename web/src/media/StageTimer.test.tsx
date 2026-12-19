import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { callsApi } = vi.hoisted(() => ({ callsApi: { setTimer: vi.fn().mockResolvedValue({}) } }));
vi.mock("../api/calls", () => ({ callsApi }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { StageTimer, timerLeft, timerText } = await import("./StageTimer");

describe("meeting stage timer (T-746)", () => {
  it("counts down while running and holds while paused", () => {
    const now = Date.parse("2026-12-20T10:00:00Z");
    expect(timerLeft({ seconds: 300, endsAt: "2026-12-20T10:02:05Z", remainingSeconds: null }, now)).toBe(125);
    expect(timerLeft({ seconds: 300, endsAt: null, remainingSeconds: 42 }, now)).toBe(42);
    expect(timerLeft({ seconds: 300, endsAt: "2026-12-20T09:59:00Z", remainingSeconds: null }, now)).toBe(0);
    expect(timerText(125)).toBe("02:05");
    expect(timerText(3725)).toBe("1:02:05");
  });

  it("shows everyone the time left; organisers start, pause and stop it", () => {
    const { rerender } = render(<StageTimer callId="c1" timer={{ seconds: 300, endsAt: null, remainingSeconds: 90 }} canSet={false} open />);
    expect(screen.getByRole("timer").textContent).toContain("01:30");
    expect(screen.queryByRole("button", { name: "call.timer.start" })).toBeNull();
    rerender(<StageTimer callId="c1" timer={null} canSet open />);
    fireEvent.change(screen.getByRole("spinbutton"), { target: { value: "2" } });
    fireEvent.click(screen.getByRole("button", { name: "call.timer.start" }));
    expect(callsApi.setTimer).toHaveBeenCalledWith("c1", 0, 120);
    rerender(<StageTimer callId="c1" timer={{ seconds: 120, endsAt: new Date(Date.now() + 60000).toISOString(), remainingSeconds: null }} canSet open />);
    fireEvent.click(screen.getByRole("button", { name: "call.timer.pause" }));
    expect(callsApi.setTimer).toHaveBeenCalledWith("c1", 1, undefined);
    fireEvent.click(screen.getByRole("button", { name: "call.timer.stop" }));
    expect(callsApi.setTimer).toHaveBeenCalledWith("c1", 4, undefined);
  });
});
