import { describe, expect, it } from "vitest";
import { highlightMatches } from "./searchHighlight";

const marked = (text: string, query: string, lead?: number) =>
  highlightMatches(text, query, lead).map((piece) => (piece.match ? `[${piece.text}]` : piece.text)).join("");

describe("highlightMatches", () => {
  it("marks every match ignoring case and Vietnamese accents, like the server", () => {
    expect(marked("Họp với anh Đặng, rồi gọi dang sau", "dang")).toBe("Họp với anh [Đặng], rồi gọi [dang] sau");
    expect(marked("Họp với anh", "HOP VOI")).toBe("[Họp với] anh");
    expect(marked("Mca voi mosa", "MCA")).toBe("[Mca] voi mosa");
  });

  it("keeps decomposed accents and emoji whole", () => {
    const decomposed = "Đa\u0300ng tre\u0302n";
    expect(marked(decomposed, "dang")).toBe(`[${"Đa\u0300ng"}] tre\u0302n`);
    expect(marked("hi 😀 ok 😀", "ok")).toBe("hi 😀 [ok] 😀");
    expect(marked("ve\u0300 nha\u0300", "ve")).toBe("[ve\u0300] nha\u0300");
  });

  it("returns the text unmarked when nothing matches or the query is empty", () => {
    expect(marked("plain text", "zz")).toBe("plain text");
    expect(marked("plain text", "  ")).toBe("plain text");
    expect(highlightMatches("", "a")).toEqual([]);
  });

  it("treats wildcard and regex characters literally", () => {
    expect(marked("ran 100% and 1_0 (a.b)", "100%")).toBe("ran [100%] and 1_0 (a.b)");
    expect(marked("ran 100% and 1_0 (a.b)", "a.b")).toBe("ran 100% and 1_0 ([a.b])");
  });

  it("cuts a long start at a word so a far match is visible", () => {
    const text = "one two three four five six seven eight nine ten eleven twelve target end";
    const result = marked(text, "target", 20);
    expect(result.startsWith("…")).toBe(true);
    expect(result).toContain("[target] end");
    expect(result.length).toBeLessThan(text.length);
    expect(result.slice(1).split(" ")[0]).not.toBe("");
  });

  it("never starts the cut inside a surrogate pair", () => {
    const text = "😀".repeat(40) + "needle";
    const pieces = highlightMatches(text, "needle", 10);
    const start = pieces[1]?.text ?? "";
    expect(start.charCodeAt(0)).not.toBeGreaterThanOrEqual(0xdc00);
  });
});
