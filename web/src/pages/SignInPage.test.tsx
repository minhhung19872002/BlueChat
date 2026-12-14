import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import i18n from "../i18n";
import { SignInPage } from "./Pages";

const assign = vi.fn();
const original = window.location;
beforeEach(() => {
  localStorage.clear();
  Object.defineProperty(window, "location", { configurable: true, value: { ...original, pathname: "/chat", search: "", assign } });
});
afterEach(() => { cleanup(); vi.clearAllMocks(); Object.defineProperty(window, "location", { configurable: true, value: original }); });

describe("staying signed in (T-519)", () => {
  it("asks for a lasting session only when chosen, and remembers the choice in this browser", async () => {
    await i18n.changeLanguage("en");
    const { unmount } = render(<SignInPage />);
    const stay = screen.getByRole<HTMLInputElement>("checkbox", { name: "Stay signed in on this browser" });
    expect(stay.checked).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Sign in with BlueID" }));
    expect(assign.mock.calls[0]![0]).not.toContain("stay=");

    unmount();
    render(<SignInPage />);
    fireEvent.click(screen.getByRole("checkbox", { name: "Stay signed in on this browser" }));
    fireEvent.click(screen.getByRole("button", { name: "Sign in with BlueID" }));
    expect(assign.mock.calls[1]![0]).toContain("stay=1");
    cleanup();
    render(<SignInPage />);
    expect(screen.getByRole<HTMLInputElement>("checkbox", { name: "Stay signed in on this browser" }).checked).toBe(true);
  });
});
