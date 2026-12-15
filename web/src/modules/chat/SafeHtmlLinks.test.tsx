import { cleanup, render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("../../api/customEmojis", () => ({ customEmojiImage: vi.fn() }));
afterEach(cleanup);
const { SafeHtml, shortLink } = await import("./SafeHtml");

describe("long addresses in messages (T-691)", () => {
  const long = "https://docs.example.com/projects/2026/quarterly-planning/reports/final-version.pdf?download=true";

  it("shows a long bare address shortened, the whole address on hover, opening the same page", () => {
    const { container } = render(<SafeHtml html={`<p>See <a href="${long}">${long}</a></p>`} />);
    const link = container.querySelector("a")!;
    expect(link.textContent).toBe(shortLink(long));
    expect(link.textContent).toBe("https://docs.example.com/projects/2026/q…f?download=true");
    expect(link.title).toBe(long);
    expect(link.getAttribute("href")).toBe(long);
  });

  it("leaves short addresses and links with their own words as they are", () => {
    const { container } = render(<SafeHtml html={`<p><a href="https://example.com/a">https://example.com/a</a> <a href="${long}">the report</a></p>`} />);
    const [short, named] = container.querySelectorAll("a");
    expect(short!.textContent).toBe("https://example.com/a");
    expect(short!.title).toBe("");
    expect(named!.textContent).toBe("the report");
  });
});
