import { act, cleanup, render, screen } from "@testing-library/react";
import { useRef } from "react";
import { MemoryRouter, useNavigate } from "react-router-dom";
import { afterEach, expect, it } from "vitest";
import shell from "./AppShell.tsx?raw";
import { useFreshScroll } from "./useFreshScroll";

afterEach(cleanup);

let go: (to: string) => void = () => undefined;
function Page() {
  const main = useRef<HTMLElement>(null);
  go = useNavigate();
  useFreshScroll(main);
  return <main ref={main}>page</main>;
}

it("another screen opens at its top, the same one stays where it was read (BUG-320)", () => {
  render(<MemoryRouter initialEntries={["/calendar"]}><Page /></MemoryRouter>);
  const main = screen.getByRole("main");
  main.scrollTop = 442;
  act(() => go("/calendar?day=2"));
  expect(main.scrollTop).toBe(442);
  act(() => go("/settings"));
  expect(main.scrollTop).toBe(0);
  main.scrollTop = 300;
  act(() => go("/chat#part"));
  expect(main.scrollTop).toBe(300); // the part of the page scrolls itself into view
  expect(shell).toContain("useFreshScroll(main)");
});

it("the app bar's tip names an icon only where its label is not shown, so it never covers the top of a screen just opened (BUG-321)", () => {
  expect(shell).toMatch(/<Tooltip title=\{labelled \? undefined : t\(`nav\.\$\{a\.key\}`\)\} placement="right">/);
  expect(shell).toContain("const labelled = narrow || (appBarLabels && !rail.collapsed);");
});
