import { act, cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { RTT_IDLE_MS, RttPanel } from "./RttPanel";

afterEach(() => { cleanup(); vi.useRealTimers(); vi.unstubAllGlobals(); });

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

describe("RTT window and text style (T-845)", () => {
  it("opens the feed in its own window and comes back when that window closes", async () => {
    const doc = document.implementation.createHTMLDocument("popup");
    const listeners: Record<string, () => void> = {};
    const popup = { document: doc, closed: false, close: vi.fn(() => { popup.closed = true; }),
      addEventListener: (name: string, fn: () => void) => { listeners[name] = fn; }, removeEventListener: vi.fn() };
    const open = vi.spyOn(window, "open").mockReturnValue(popup as unknown as Window);
    render(<RttPanel feed={[{ participant: "bob", text: "Hi there" }]} drafts={{}} participants={[{ id: "bob", name: "Bob" }]} selfId="me"
      canType onType={vi.fn()} onClose={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Open RTT in a new window" }));
    expect(open).toHaveBeenCalled();
    expect(within(doc.body).getByText("Hi there")).toBeTruthy();
    expect(screen.getByText("Real-time text is open in its own window.")).toBeTruthy();
    act(() => listeners.pagehide?.());
    expect(screen.getByText("Hi there")).toBeTruthy();
    open.mockRestore();
  });

  it("offers no window of its own in a Windows app that cannot open it (BUG-367)", () => {
    vi.stubGlobal("chrome", { webview: { postMessage: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn() } });
    const panel = <RttPanel feed={[]} drafts={{}} participants={[]} selfId="me" canType onType={vi.fn()} onClose={vi.fn()} />;
    const old = render(panel);
    expect(screen.queryByRole("button", { name: "Open RTT in a new window" })).toBeNull();
    old.unmount();
    vi.stubGlobal("bluechatHost", { drawnWindows: true });
    render(panel);
    expect(screen.getByRole("button", { name: "Open RTT in a new window" })).toBeTruthy();
  });

  it("keeps the chosen text size and colour on this device", () => {
    localStorage.removeItem("bc.rtt.style");
    render(<RttPanel feed={[]} drafts={{}} participants={[]} selfId="me" canType={false} onType={vi.fn()} onClose={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Text style" }));
    fireEvent.change(screen.getByLabelText("Text size"), { target: { value: "large" } });
    fireEvent.change(screen.getByLabelText("Text colour"), { target: { value: "yellow" } });
    expect(screen.getByRole("complementary", { name: "Real-time text" }).className).toContain("bc-rtt-size-large bc-rtt-color-yellow");
    expect(JSON.parse(localStorage.getItem("bc.rtt.style")!)).toEqual({ size: "large", color: "yellow" });
    localStorage.removeItem("bc.rtt.style");
  });
});
