import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { PanelSizer, usePanelWidth, readPanelWidth, PANEL_DEFAULT, PANEL_MAX, PANEL_MIN } = await import("./PanelSizer");
afterEach(() => { cleanup(); localStorage.clear(); });

function Panel() {
  const [width, setWidth] = usePanelWidth();
  return <aside data-testid="panel" data-width={width}><PanelSizer width={width} onWidth={setWidth} /></aside>;
}
const width = () => Number(screen.getByTestId("panel").dataset.width);

describe("People panel width (T-755)", () => {
  it("widens towards the content with the keys, stays in bounds and is remembered", () => {
    render(<Panel />);
    const edge = screen.getByRole("separator", { name: "call.panelWidth" });
    expect(width()).toBe(PANEL_DEFAULT);
    fireEvent.keyDown(edge, { key: "ArrowLeft" });
    expect(width()).toBe(PANEL_DEFAULT + 1);
    fireEvent.keyDown(edge, { key: "Home" });
    expect(width()).toBe(PANEL_MIN);
    fireEvent.keyDown(edge, { key: "ArrowRight" });
    expect(width()).toBe(PANEL_MIN);
    fireEvent.keyDown(edge, { key: "End" });
    expect(readPanelWidth()).toBe(PANEL_MAX);
    fireEvent.doubleClick(edge);
    expect(width()).toBe(PANEL_DEFAULT);
  });

  it("expands to the widest size and restores the size before", () => {
    function Wrapper() {
      const [w, setW] = useState(25);
      return <><span data-testid="w">{w}</span><PanelSizer width={w} onWidth={setW} /></>;
    }
    render(<Wrapper />);
    fireEvent.click(screen.getByRole("button", { name: "call.panelExpand" }));
    expect(screen.getByTestId("w").textContent).toBe(String(PANEL_MAX));
    fireEvent.click(screen.getByRole("button", { name: "call.panelRestore" }));
    expect(screen.getByTestId("w").textContent).toBe("25");
  });
});
