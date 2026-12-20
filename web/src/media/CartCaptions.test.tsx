import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { handlers } = vi.hoisted(() => ({ handlers: new Set<(event: { type: string; payload: unknown }) => void>() }));
vi.mock("../realtime/gateway", () => ({ onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); } }));
afterEach(() => { cleanup(); handlers.clear(); vi.useRealTimers(); });
const { CartCaptions } = await import("./CartCaptions");

const caption = (callId: string, sequence: number, text: string) =>
  act(() => handlers.forEach((handler) => handler({ type: "call.cart", payload: { callId, sequence, text, language: "en-us" } })));

describe("CART captions (T-793)", () => {
  it("shows this meeting's last three lines in the captioner's order, once each, and lets them fade", () => {
    vi.useFakeTimers();
    render(<CartCaptions callId="c1" />);
    caption("c1", 2, "Second");
    caption("c1", 1, "First");
    caption("other", 3, "Another meeting");
    caption("c1", 2, "Second");
    const log = screen.getByRole("log", { name: "call.cartCaptions" });
    expect([...log.querySelectorAll("p")].map((p) => p.textContent)).toEqual(["First", "Second"]);
    caption("c1", 3, "Third");
    caption("c1", 4, "Fourth");
    expect([...log.querySelectorAll("p")].map((p) => p.textContent)).toEqual(["Second", "Third", "Fourth"]);
    act(() => { vi.advanceTimersByTime(11_000); });
    expect(log.querySelectorAll("p")).toHaveLength(0);
  });
});
