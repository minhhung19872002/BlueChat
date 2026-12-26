import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { named, startIconTips, TIP_DELAY_MS } from "./iconTips";

let stop: () => void;
beforeEach(() => {
  vi.useFakeTimers();
  // jsdom lays nothing out; the tip goes away with a button that has no box.
  vi.spyOn(Element.prototype, "getClientRects").mockReturnValue([{}] as unknown as DOMRectList);
  stop = startIconTips();
});
afterEach(() => { stop(); cleanup(); vi.useRealTimers(); vi.restoreAllMocks(); });

const tip = () => document.querySelector(".bc-icon-tip");
const over = (element: Element, pointerType = "mouse") => {
  const event = new MouseEvent("pointerover", { bubbles: true });
  Object.defineProperty(event, "pointerType", { value: pointerType });
  act(() => { element.dispatchEvent(event); vi.advanceTimersByTime(TIP_DELAY_MS); });
};
const buttons = () => render(<div><button {...named("Reply", "r")}><svg /></button><button {...named("Format", "Ctrl+Shift+X")} aria-expanded={false}>x</button><p>text</p></div>);

describe("names of icon buttons (T-994)", () => {
  it("shows the name and the shortcut on hover, and goes when the pointer leaves", () => {
    buttons();
    over(document.querySelector("svg")!);
    expect(tip()?.textContent).toBe("ReplyR");
    over(screen.getByText("text"));
    expect(tip()).toBeNull();
  });

  it("shows it at once on keyboard focus, and Escape, a click or leaving takes it away", () => {
    buttons();
    const [reply, format] = screen.getAllByRole("button") as [HTMLElement, HTMLElement];
    vi.spyOn(Element.prototype, "matches").mockReturnValue(true); // :focus-visible, which jsdom does not work out
    act(() => reply.focus());
    expect(tip()?.textContent).toBe("ReplyR");
    fireEvent.keyDown(reply, { key: "Escape" });
    expect(tip()).toBeNull();
    act(() => format.focus());
    expect(tip()?.textContent).toBe("FormatCtrl+Shift+X");
    fireEvent.click(format);
    expect(tip()).toBeNull();
  });

  it("stays away on touch, over an open menu, and once the button is gone", () => {
    const { rerender } = buttons();
    over(screen.getByRole("button", { name: "Reply" }), "touch");
    expect(tip()).toBeNull();
    rerender(<div><button {...named("Reply")} aria-expanded>x</button><button {...named("Save")}>s</button></div>);
    over(screen.getByRole("button", { name: "Reply" }));
    expect(tip()).toBeNull();
    over(screen.getByRole("button", { name: "Save" }));
    expect(tip()?.textContent).toBe("Save");
    rerender(<div />);
    act(() => { vi.advanceTimersByTime(300); });
    expect(tip()).toBeNull();
  });

  it("is said once: the button keeps its name, the tip is hidden from screen readers", () => {
    buttons();
    const format = screen.getByRole("button", { name: "Format" });
    over(format);
    expect(tip()?.getAttribute("aria-hidden")).toBe("true");
    expect(format.getAttribute("aria-describedby") ?? format.getAttribute("title")).toBeNull();
    expect(format.getAttribute("aria-keyshortcuts")).toBe("Control+Shift+X");
    expect(screen.getByRole("button", { name: "Reply" }).hasAttribute("aria-keyshortcuts")).toBe(false);
  });
});
