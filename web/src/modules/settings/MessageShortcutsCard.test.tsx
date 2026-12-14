import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { MessageShortcutsCard } from "./MessageShortcutsCard";

afterEach(cleanup);
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });

describe("message shortcuts card (T-536)", () => {
  it("shows the keys in effect, takes a new key, turns one off, and refuses a key another action uses", () => {
    const apply = vi.fn();
    render(<MessageShortcutsCard settings={{ messageShortcuts: { forward: "" } } as never} apply={apply} />);
    const reply = screen.getByLabelText("Reply") as HTMLInputElement;
    expect(reply.value).toBe("R");
    expect((screen.getByLabelText("Forward") as HTMLInputElement).value).toBe("Off");
    expect((screen.getByLabelText("Delete") as HTMLInputElement).value).toBe("Delete key");
    fireEvent.keyDown(reply, { key: "Q" });
    expect(apply).toHaveBeenLastCalledWith({ messageShortcuts: { forward: "", reply: "q" } });
    fireEvent.keyDown(reply, { key: "Backspace" });
    expect(apply).toHaveBeenLastCalledWith({ messageShortcuts: { forward: "", reply: "" } });
    apply.mockClear();
    fireEvent.keyDown(reply, { key: "e" });
    expect(apply).not.toHaveBeenCalled();
    expect(screen.getByText("Another action already uses that key.")).toBeTruthy();
  });
});
