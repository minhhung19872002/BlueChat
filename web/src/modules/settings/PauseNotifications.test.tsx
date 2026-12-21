import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { useSession } from "../../store/session";
import { mutedAll } from "../../notify/quietInCall";
import { PauseNotifications, pauseEnd } from "./PauseNotifications";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => cleanup());

describe("pausing all notifications (T-850)", () => {
  it("offers durations, shows until when and resumes", () => {
    const onChange = vi.fn();
    const { rerender } = render(<PauseNotifications until={null} onChange={onChange} />);
    fireEvent.mouseDown(screen.getByRole("combobox"));
    fireEvent.click(screen.getByText("1 hour"));
    const end = Date.parse(onChange.mock.calls[0]![0] as string);
    expect(Math.abs(end - (Date.now() + 3_600_000))).toBeLessThan(5_000);
    rerender(<PauseNotifications until={new Date(end).toISOString()} onChange={onChange} />);
    expect(screen.getByRole("status").textContent).toContain("Paused until");
    fireEvent.click(screen.getByRole("button", { name: "Resume" }));
    expect(onChange).toHaveBeenLastCalledWith(null);
  });

  it("ends tomorrow at 8:00 and counts as muted only while it lasts", () => {
    const end = new Date(pauseEnd("tomorrow", new Date(2027, 0, 5, 22, 30)));
    expect([end.getDate(), end.getHours(), end.getMinutes()]).toEqual([6, 8, 0]);
    useSession.setState({ settings: { notificationsPausedUntil: new Date(Date.now() + 60_000).toISOString() } as never });
    expect(mutedAll()).toBe(true);
    expect(mutedAll(Date.now() + 120_000)).toBe(false);
    useSession.setState({ settings: null as never });
  });
});
