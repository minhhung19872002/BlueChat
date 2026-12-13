import { afterEach, describe, expect, it } from "vitest";
import { moveSection, windowSections } from "./sections";
import { shellShortcut } from "./AppShell";

afterEach(() => { document.body.innerHTML = ""; });

describe("moving between the parts of the window (T-413)", () => {
  it("goes round the top bar, the app bar and the panes of the open app, landing on what is chosen there", () => {
    document.body.innerHTML = `
      <header class="bc-topbar"><input aria-label="search"></header>
      <nav class="bc-rail"><a href="/a">A</a><a href="/b" aria-current="page">B</a></nav>
      <main id="bc-main" tabindex="-1">
        <aside aria-label="List"><button>One</button><button aria-current="true">Two</button></aside>
        <section aria-label="Thread"><section aria-label="Inner"><button>Deep</button></section><button>Send</button></section>
      </main>`;
    expect(windowSections().map((s) => s.getAttribute("aria-label") ?? s.className)).toEqual(["bc-topbar", "bc-rail", "List", "Thread"]);
    expect(moveSection(1)!.getAttribute("aria-label")).toBe("search");
    expect(moveSection(1)!.textContent).toBe("B");
    expect(moveSection(1)!.textContent).toBe("Two");
    expect(moveSection(1)!.textContent).toBe("Deep");
    expect(moveSection(1)!.getAttribute("aria-label")).toBe("search"); // round again
    expect(moveSection(-1)!.textContent).toBe("Deep");
  });

  it("is Ctrl+F6 forwards and Ctrl+Shift+F6 back", () => {
    const k = (shiftKey: boolean) => shellShortcut({ ctrlKey: true, metaKey: false, shiftKey, altKey: false, key: "F6", code: "F6" });
    expect(k(false)).toBe("nextSection");
    expect(k(true)).toBe("previousSection");
  });
});
