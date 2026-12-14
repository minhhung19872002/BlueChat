import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ReadingView } from "./ReadingView";
import { useSession } from "../../store/session";

afterEach(() => { cleanup(); localStorage.removeItem("bc.reading.size"); localStorage.removeItem("bc.reading"); });

describe("reading view (T-355)", () => {
  it("shows the message large, changes and keeps the text size, reads it aloud and stops when closed", async () => {
    let finish = () => undefined as void;
    const speech = { speak: vi.fn((_text: string, _lang: string, onEnd: () => void) => { finish = onEnd; }), cancel: vi.fn() };
    render(<ReadingView author="Lan" text="Kế hoạch quý một" speech={speech} />);
    fireEvent.click(screen.getByRole("button", { name: "Reading view" }));
    expect(await screen.findByRole("dialog", { name: "Message from Lan" })).toBeTruthy();
    const body = screen.getByText("Kế hoạch quý một");
    expect(body.style.fontSize).toBe("1.5rem");
    fireEvent.click(screen.getByRole("button", { name: "Larger text" }));
    expect(body.style.fontSize).toBe("1.875rem");
    expect(JSON.parse(localStorage.getItem("bc.reading")!).size).toBe(1.875);

    fireEvent.click(screen.getByRole("button", { name: "Read aloud" }));
    expect(speech.speak).toHaveBeenCalledWith("Kế hoạch quý một", "en", expect.any(Function), expect.objectContaining({ rate: 1 }));
    expect(screen.getByRole("button", { name: "Stop reading" }).getAttribute("aria-pressed")).toBe("true");
    finish();
    expect(await screen.findByRole("button", { name: "Read aloud" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Read aloud" }));
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(speech.cancel).toHaveBeenCalled();
  });

  it("has no read-aloud button without speech in the browser", async () => {
    render(<ReadingView author="Lan" text="hi" speech={null} />);
    fireEvent.click(screen.getByRole("button", { name: "Reading view" }));
    await screen.findByRole("dialog");
    expect(screen.queryByRole("button", { name: "Read aloud" })).toBeNull();
  });

  it("marks the word being read, changes speed at once, and keeps spacing and page colour (T-474)", async () => {
    type Options = { rate?: number; onWord?: (word: { start: number; length: number }) => void };
    const calls: Options[] = [];
    const speech = { speak: vi.fn((_t: string, _l: string, _e: () => void, options?: Options) => { calls.push(options ?? {}); }), cancel: vi.fn() };
    localStorage.setItem("bc.reading.size", "2.25");
    render(<ReadingView author="Lan" text="Kế hoạch quý một" speech={speech} />);
    fireEvent.click(screen.getByRole("button", { name: "Reading view" }));
    await screen.findByRole("dialog");
    // The size kept by the first reading view still counts.
    expect(document.querySelector<HTMLElement>(".bc-reading-text")!.style.fontSize).toBe("2.25rem");

    fireEvent.click(screen.getByRole("button", { name: "Read aloud" }));
    act(() => calls[0]!.onWord!({ start: 3, length: 5 }));
    expect(document.querySelector(".bc-reading-word")!.textContent).toBe("hoạch");

    fireEvent.change(screen.getByRole("combobox", { name: "Speed" }), { target: { value: "1.5" } });
    expect(speech.speak).toHaveBeenCalledTimes(2);
    expect(calls[1]!.rate).toBe(1.5);
    expect(document.querySelector(".bc-reading-word")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Wider spacing" }));
    expect(document.querySelector(".bc-reading-text")!.classList.contains("is-wide")).toBe(true);
    fireEvent.change(screen.getByRole("combobox", { name: "Page" }), { target: { value: "night" } });
    expect(document.querySelector(".bc-reading.is-night")).not.toBeNull();
    expect(JSON.parse(localStorage.getItem("bc.reading")!)).toEqual({ size: 2.25, rate: 1.5, wide: true, page: "night" });
  });

  it("is not offered when the messaging policy turns it off (T-475)", () => {
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), readingView: false } as never });
    try {
      render(<ReadingView author="Lan" text="hi" speech={null} />);
      expect(screen.queryByRole("button", { name: "Reading view" })).toBeNull();
    } finally {
      useSession.setState({ me: before });
    }
  });
});
