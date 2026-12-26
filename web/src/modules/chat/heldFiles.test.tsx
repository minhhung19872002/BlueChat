import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, expect, it } from "vitest";
import { holdFiles, useHeldNames } from "./heldFiles";

afterEach(() => { cleanup(); holdFiles("a", [], []); holdFiles("b", [], []); });

function Names() {
  return <p>{[...useHeldNames()].map(([id, names]) => `${id}: ${names}`).join(" | ") || "none"}</p>;
}

it("says which chats have files waiting, as they are attached and sent or removed (T-971)", () => {
  render(<Names />);
  expect(screen.getByText("none")).toBeTruthy();
  act(() => holdFiles("a", [new File(["1"], "plan.pdf"), new File(["2"], "photo.png")], []));
  act(() => holdFiles("b", [new File(["3"], "b.txt")], []));
  expect(screen.getByText("a: plan.pdf, photo.png | b: b.txt")).toBeTruthy();
  act(() => holdFiles("a", [], []));
  expect(screen.getByText("b: b.txt")).toBeTruthy();
});
