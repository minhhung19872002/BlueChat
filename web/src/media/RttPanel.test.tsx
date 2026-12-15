import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { RTT_IDLE_MS, RttPanel } from "./RttPanel";

afterEach(() => { cleanup(); vi.useRealTimers(); });

describe("real-time text (T-639)", () => {
  it("sends every keystroke, ends the message when I stop typing or press Enter, and shows others' text as they type", () => {
    vi.useFakeTimers();
    const onType = vi.fn();
    render(<RttPanel feed={[{ participant: "bob", text: "Hi there" }, { participant: "me", text: "Hello" }]} drafts={{ bob: "How a" }}
      participants={[{ id: "bob", name: "Bob" }]} selfId="me" canType onType={onType} onClose={vi.fn()} />);
    expect(screen.getByText("Hi there").textContent).toContain("Hi there");
    expect(screen.getByText("You")).toBeTruthy();
    expect(screen.getByText("Bob is typing:")).toBeTruthy();
    expect(screen.getByText("How a")).toBeTruthy();

    const box = screen.getByRole("textbox", { name: "Type here: others see it as you type" });
    fireEvent.change(box, { target: { value: "O" } });
    fireEvent.change(box, { target: { value: "OK" } });
    expect(onType.mock.calls).toEqual([["O", false], ["OK", false]]);
    act(() => { vi.advanceTimersByTime(RTT_IDLE_MS); });
    expect(onType).toHaveBeenLastCalledWith("OK", true);
    expect((box as HTMLTextAreaElement).value).toBe("");

    fireEvent.change(box, { target: { value: "Yes" } });
    fireEvent.keyDown(box, { key: "Enter" });
    expect(onType).toHaveBeenLastCalledWith("Yes", true);
    act(() => { vi.advanceTimersByTime(RTT_IDLE_MS); });
    expect(onType.mock.calls.filter(([, done]) => done)).toHaveLength(2);
  });

  it("only shows the text to someone not allowed to type", () => {
    render(<RttPanel feed={[]} drafts={{}} participants={[]} selfId="me" canType={false} onType={vi.fn()} onClose={vi.fn()} />);
    expect(screen.queryByRole("textbox")).toBeNull();
  });
});
