import { cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { Watermark } from "./Watermark";

afterEach(cleanup);

describe("watermark (T-596)", () => {
  it("draws my own address in a slanted pattern over the whole picture, hidden from screen readers", () => {
    const { container } = render(<div style={{ position: "relative" }}><Watermark text="an@acme.test" /><Watermark text="an@acme.test" /></div>);
    const [first, second] = [...container.querySelectorAll("svg.bc-call-watermark")] as [Element, Element];
    expect(first.getAttribute("aria-hidden")).toBe("true");
    expect(first.querySelector("text")?.textContent).toBe("an@acme.test");
    expect(first.querySelector("pattern")?.getAttribute("patternTransform")).toBe("rotate(-25)");
    // Each watermark has its own pattern, so two on one page never share an id.
    const id = (svg: Element) => svg.querySelector("pattern")!.id;
    expect(id(first)).not.toBe(id(second));
    expect(first.querySelector("rect")?.getAttribute("fill")).toBe(`url(#${id(first)})`);
  });

  it("is as faint and laid out as the organiser's policy says (T-759)", () => {
    const { container } = render(<><Watermark text="an@acme.test" opacity={40} pattern="Centered" /><Watermark text="an@acme.test" /></>);
    const [centred, tiled] = [...container.querySelectorAll("svg.bc-call-watermark")] as [SVGElement, SVGElement];
    expect(centred.getAttribute("data-pattern")).toBe("Centered");
    expect(centred.querySelector("pattern")).toBeNull();
    expect(centred.querySelectorAll("text")).toHaveLength(1);
    expect((centred.querySelector("text") as SVGTextElement).style.fillOpacity).toBe("0.4");
    expect(tiled.getAttribute("data-pattern")).toBe("Tiled");
    expect((tiled.querySelector("text") as SVGTextElement).style.fillOpacity).toBe("0.22");
  });
});
