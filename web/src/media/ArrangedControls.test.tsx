import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import type React from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ArrangedControls, arranged, moved, readArrangement } from "./ArrangedControls";

afterEach(() => { cleanup(); localStorage.clear(); });

const items = (): [string, React.ReactNode][] => [
  ["share", <button key="s" type="button">Share</button>],
  ["record", false],
  ["chat", <button key="c" type="button">Chat</button>],
  ["people", <button key="p" type="button">People</button>],
];
const bar = () => [...document.querySelectorAll(".bc-call-control-slot")].map((slot) => slot.getAttribute("data-control"));

describe("arranging the meeting controls (T-603)", () => {
  it("orders by my choice first, then the rest, and moves a key before another or by one place", () => {
    expect(arranged(["a", "b", "c"], ["c", "x"])).toEqual(["c", "a", "b"]);
    expect(moved(["a", "b", "c"], "c", "a")).toEqual(["c", "a", "b"]);
    expect(moved(["a", "b", "c"], "a", 1)).toEqual(["b", "a", "c"]);
    expect(moved(["a", "b", "c"], "a", -1)).toEqual(["a", "b", "c"]);
  });

  it("unpins a control under More, moves one, keeps it for later calls and resets", () => {
    render(<ArrangedControls items={items()} />);
    expect(bar()).toEqual(["share", "chat", "people"]);
    fireEvent.click(screen.getByRole("button", { name: "call.moreControls" }));
    fireEvent.click(screen.getByRole("button", { name: "call.arrangeControls" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "call.control_chat" }));
    expect(bar()).toEqual(["share", "people"]);
    // The unpinned control still works, from More.
    expect(screen.getByRole("group", { name: "call.moreControls" }).textContent).toContain("Chat");
    fireEvent.click(screen.getAllByRole("button", { name: "call.moveControlLater" })[0]!);
    // Share goes after Chat, which waits under More: the bar looks the same, the order is kept.
    expect(readArrangement().order).toEqual(["chat", "share", "people", "record"]);
    expect(readArrangement().unpinned).toEqual(["chat"]);
    cleanup();
    render(<ArrangedControls items={items()} />);
    expect(bar()).toEqual(["share", "people"]);
    fireEvent.click(screen.getByRole("button", { name: "call.moreControls" }));
    fireEvent.click(screen.getByRole("button", { name: "call.arrangeControls" }));
    fireEvent.click(screen.getByRole("button", { name: "call.resetControls" }));
    expect(bar()).toEqual(["share", "chat", "people"]);
    expect(localStorage.getItem("bc.call.controls")).toBeNull();
  });

  it("keeps controls used now and then under More, named and usable, until they are pinned (T-944)", () => {
    const onNotes = vi.fn();
    const all = (): [string, React.ReactNode][] => [...items(), ["notes", <button key="n" type="button" onClick={onNotes}>N</button>]];
    render(<ArrangedControls items={all()} />);
    expect(bar()).toEqual(["share", "chat", "people"]);
    const more = screen.getByRole("button", { name: "call.moreControls" });
    fireEvent.click(more);
    fireEvent.click(screen.getByText("call.control_notes"));
    expect(onNotes).toHaveBeenCalledTimes(1);
    expect(more.getAttribute("aria-expanded")).toBe("false");
    fireEvent.click(more);
    fireEvent.keyDown(document.body, { key: "Escape" });
    expect(more.getAttribute("aria-expanded")).toBe("false");
    fireEvent.click(more);
    fireEvent.click(screen.getByRole("button", { name: "call.arrangeControls" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "call.control_notes" }));
    expect(bar()).toEqual(["share", "chat", "people", "notes"]);
    expect(readArrangement().pinned).toEqual(["notes"]);
    // Someone who arranged the bar when everything was on it keeps it.
    cleanup();
    localStorage.setItem("bc.call.controls", JSON.stringify({ order: [], unpinned: ["chat"] }));
    render(<ArrangedControls items={all()} />);
    expect(bar()).toEqual(["share", "people", "notes"]);
  });

  it("drops a dragged control before another", () => {
    render(<ArrangedControls items={items()} />);
    const slot = (key: string) => document.querySelector(`[data-control="${key}"]`)!;
    fireEvent.dragStart(slot("people"));
    fireEvent.dragOver(slot("share"));
    fireEvent.drop(slot("share"));
    expect(bar()).toEqual(["people", "share", "chat"]);
  });
});
