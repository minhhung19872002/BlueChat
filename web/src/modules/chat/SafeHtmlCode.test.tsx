import { cleanup, fireEvent, render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("../../api/customEmojis", () => ({ customEmojiImage: vi.fn() }));
afterEach(cleanup);
const { SafeHtml } = await import("./SafeHtml");

describe("code blocks in messages (T-316)", () => {
  it("number the lines of a block of more than one line, outside the code a copy takes", () => {
    const { container } = render(<SafeHtml html={"<pre><code class=\"language-js\">const a = 1;\nconst b = 2;\nreturn a + b;\n</code></pre>"} />);
    const gutter = container.querySelector(".bc-code-lines")!;
    expect(gutter.textContent).toBe("1\n2\n3");
    expect(gutter.getAttribute("aria-hidden")).toBe("true");
    expect(container.querySelector("pre")!.classList.contains("has-line-numbers")).toBe(true);
    expect(container.querySelector("code")!.textContent).toBe("const a = 1;\nconst b = 2;\nreturn a + b;\n");
  });

  it("wrap long lines for this reader with Wrap text, without line numbers while wrapped (T-583)", () => {
    const { container } = render(<SafeHtml html={"<pre><code>a\nb\n</code></pre>"} />);
    const pre = container.querySelector("pre")!;
    const wrap = container.querySelector<HTMLButtonElement>(".bc-code-wrap")!;
    expect(wrap.getAttribute("aria-pressed")).toBe("false");
    fireEvent.click(wrap);
    expect(pre.classList.contains("is-wrapped")).toBe(true);
    expect(wrap.getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(wrap);
    expect(pre.classList.contains("is-wrapped")).toBe(false);
  });

  it("leave a one-line block and inline code as they are", () => {
    const { container } = render(<SafeHtml html={"<pre><code>npm test</code></pre><p>run <code>npm test</code></p>"} />);
    expect(container.querySelector(".bc-code-lines")).toBeNull();
  });
});
