import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { handlers } = vi.hoisted(() => ({ handlers: new Set<(event: { type: string; payload: unknown }) => void>() }));
vi.mock("../realtime/gateway", () => ({ onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); } }));
afterEach(() => { cleanup(); localStorage.clear(); handlers.clear(); vi.useRealTimers(); });
const { CartCaptions } = await import("./CartCaptions");

const caption = (callId: string, sequence: number, text: string) =>
  act(() => handlers.forEach((handler) => handler({ type: "call.cart", payload: { callId, sequence, text, language: "en-us" } })));

describe("CART captions (T-793)", () => {
  it("shows this meeting's last three lines in the captioner's order, once each, and lets them fade", () => {
    vi.useFakeTimers();
    render(<CartCaptions callId="c1" />);
    caption("c1", 2, "Second");
    caption("c1", 1, "First");
    caption("other", 3, "Another meeting");
    caption("c1", 2, "Second");
    const log = screen.getByRole("log", { name: "call.cartCaptions" });
    expect([...log.querySelectorAll("p")].map((p) => p.textContent)).toEqual(["First", "Second"]);
    caption("c1", 3, "Third");
    caption("c1", 4, "Fourth");
    expect([...log.querySelectorAll("p")].map((p) => p.textContent)).toEqual(["Second", "Third", "Fourth"]);
    act(() => { vi.advanceTimersByTime(11_000); });
    expect(log.querySelectorAll("p")).toHaveLength(0);
  });

  it("shows what comes over the call itself, for people without events here, and once when it comes both ways (T-1038)", () => {
    let say = (_sequence: number, _text: string) => undefined as void;
    const stop = vi.fn();
    const { container, unmount } = render(<CartCaptions callId="c1" listen={(add) => { say = add; return stop; }} />);
    act(() => say(1, "Welcome"));
    caption("c1", 1, "Welcome");
    act(() => say(2, "everyone"));
    expect([...container.querySelectorAll("p")].map((p) => p.textContent)).toEqual(["Welcome", "everyone"]);
    unmount();
    expect(stop).toHaveBeenCalledTimes(1);
  });

  it("looks as I choose at once, shows more lines for longer, and is remembered (T-1037)", () => {
    vi.useFakeTimers();
    const { container, unmount } = render(<CartCaptions callId="c1" />);
    for (let n = 1; n <= 6; n++) caption("c1", n, `Line ${n}`);
    const shown = () => [...container.querySelectorAll("p")].map((p) => p.textContent);
    expect(shown()).toEqual(["Line 4", "Line 5", "Line 6"]);
    fireEvent.click(screen.getByRole("button", { name: "call.captionStyle" }));
    fireEvent.change(screen.getByLabelText("call.captionLines"), { target: { value: "5" } });
    expect(shown()).toEqual(["Line 2", "Line 3", "Line 4", "Line 5", "Line 6"]);
    fireEvent.change(screen.getByLabelText("call.rttSize"), { target: { value: "large" } });
    fireEvent.change(screen.getByLabelText("call.rttColor"), { target: { value: "yellow" } });
    fireEvent.change(screen.getByLabelText("call.captionPlace"), { target: { value: "top" } });
    const look = "bc-call-captions bc-captions-top bc-captions-size-large bc-captions-color-yellow";
    expect((container.firstChild as HTMLElement).className).toBe(look);
    act(() => { vi.advanceTimersByTime(12_000); });
    expect(shown()).toHaveLength(5);
    act(() => { vi.advanceTimersByTime(6_000); });
    expect(shown()).toHaveLength(0);
    unmount();
    expect((render(<CartCaptions callId="c1" />).container.firstChild as HTMLElement).className).toBe(look);
  });

  it("keeps to the first look when what this device kept makes no sense (T-1037)", () => {
    localStorage.setItem("bc.captions.style", '{"size":"huge","lines":400}');
    const { container } = render(<CartCaptions callId="c1" />);
    expect((container.firstChild as HTMLElement).className).toBe("bc-call-captions bc-captions-bottom bc-captions-size-medium bc-captions-color-white");
  });
});
