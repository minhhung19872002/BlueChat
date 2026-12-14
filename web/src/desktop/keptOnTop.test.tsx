import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

type Listener = (event: { data: unknown }) => void;
afterEach(() => { cleanup(); delete (window as unknown as { chrome?: unknown }).chrome; vi.resetModules(); });

describe("the pinned state from the desktop host (T-469)", () => {
  it("asks the host once, then follows what it says", async () => {
    const listeners: Listener[] = [];
    const view = { postMessage: vi.fn(), addEventListener: (_: string, l: Listener) => listeners.push(l), removeEventListener: vi.fn() };
    (window as unknown as { chrome?: unknown }).chrome = { webview: view };
    const { useKeptOnTop } = await import("./keptOnTop");
    const Probe = () => <p>{useKeptOnTop() ? "pinned" : "free"}</p>;
    render(<><Probe /><Probe /></>);
    expect(screen.getAllByText("free")).toHaveLength(2);
    expect(view.postMessage.mock.calls.map((c) => JSON.parse(c[0] as string))).toEqual([{ type: "keepOnTopState" }]);
    act(() => listeners.forEach((l) => l({ data: { type: "keptOnTop", on: true } })));
    expect(screen.getAllByText("pinned")).toHaveLength(2);
    act(() => listeners.forEach((l) => l({ data: JSON.stringify({ type: "keptOnTop", on: false }) })));
    expect(screen.getAllByText("free")).toHaveLength(2);
  });

  it("is never pinned in a browser and asks nothing", async () => {
    const { useKeptOnTop } = await import("./keptOnTop");
    const Probe = () => <p>{useKeptOnTop() ? "pinned" : "free"}</p>;
    render(<Probe />);
    expect(screen.getByText("free")).toBeTruthy();
  });
});
