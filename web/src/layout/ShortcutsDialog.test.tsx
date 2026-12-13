import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import "../i18n";
import { ShortcutsDialog } from "./ShortcutsDialog";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(cleanup);

describe("keyboard shortcuts (T-200)", () => {
  it("lists the shortcuts that work: the dialog itself, settings, search, each app, find in chat and the call keys", () => {
    render(<ShortcutsDialog open onClose={() => undefined} />);
    const dialog = screen.getByRole("dialog");
    const keys = within(dialog).getAllByText((_, el) => el?.tagName === "KBD").map((k) => k.textContent);
    expect(keys).toEqual(expect.arrayContaining([expect.stringMatching(/\+\.$/), expect.stringMatching(/\+,$/), expect.stringMatching(/\+E$/),
      expect.stringMatching(/\+Shift\+1$/), expect.stringMatching(/\+F$/), expect.stringMatching(/\+Shift\+M$/), expect.stringMatching(/\+Shift\+O$/),
      expect.stringMatching(/\+Shift\+K$/)]));
    expect(within(dialog).getByText("Raise or lower your hand (in a meeting)")).toBeTruthy();
  });

  it("finds shortcuts by what they do or by their keys (T-311)", () => {
    render(<ShortcutsDialog open onClose={() => undefined} />);
    const dialog = screen.getByRole("dialog");
    const search = within(dialog).getByRole("searchbox", { name: "Search shortcuts" });
    fireEvent.change(search, { target: { value: "hand" } });
    expect(within(dialog).getByText("Raise or lower your hand (in a meeting)")).toBeTruthy();
    expect(within(dialog).getAllByText((_, el) => el?.tagName === "KBD")).toHaveLength(2); // raise or lower, and hear who has one up (T-383)
    fireEvent.change(search, { target: { value: "zzz" } });
    expect(within(dialog).getByText("No shortcut matches.")).toBeTruthy();
  });
});
