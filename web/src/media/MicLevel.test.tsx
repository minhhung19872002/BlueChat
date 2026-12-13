import { cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { MicLevel } from "./MicLevel";

afterEach(cleanup);

describe("the mic volume indicator (T-333)", () => {
  it("follows the level it is told and stops listening when gone", () => {
    let listener: ((level: number) => void) | null = null;
    const subscribe = (next: (level: number) => void) => { listener = next; return () => { listener = null; }; };
    const { container, unmount } = render(<MicLevel subscribe={subscribe} />);
    const bar = container.querySelector(".bc-call-miclevel > span") as HTMLElement;
    listener!(0.5);
    expect(bar.style.transform).toBe("scaleX(0.5)");
    listener!(1);
    expect(bar.style.transform).toBe("scaleX(1)");
    unmount();
    expect(listener).toBeNull();
  });
});
