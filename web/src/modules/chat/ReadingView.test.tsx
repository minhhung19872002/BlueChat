import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ReadingView } from "./ReadingView";

afterEach(() => { cleanup(); localStorage.removeItem("bc.reading.size"); });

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
    expect(localStorage.getItem("bc.reading.size")).toBe("1.875");

    fireEvent.click(screen.getByRole("button", { name: "Read aloud" }));
    expect(speech.speak).toHaveBeenCalledWith("Kế hoạch quý một", "en", expect.any(Function));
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
});
