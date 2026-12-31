import { describe, expect, it } from "vitest";
import { htmlToMarkdown } from "./htmlMarkdown";
import { markdownToHtml } from "./markdownHtml";

const an = (id: string, label = "An") => `<span data-type="mention" data-id="${id}">@${label}</span>`;

describe("Message HTML back to Markdown (T-1048)", () => {
  it("gives the Markdown the same message is made from", () => {
    for (const source of [
      "# Plan\n\n**bold** _it_ ~~gone~~ `x<y`\nsecond line",
      "- a\n- b\n    1. one\n    2. two\n- c",
      "> quoted\n> more\n>\n> - point",
      "```ts\nconst a = 1;\n\nb();\n```",
      "| A | B |\n| --- | --- |\n| 1 | 2 |",
      "[site](https://example.com/a)\n\n---\n\nend",
    ]) {
      const html = markdownToHtml(source);
      expect(markdownToHtml(htmlToMarkdown(html).source)).toBe(html);
    }
    expect(htmlToMarkdown("<p>one<br>two</p><p>three</p>").source).toBe("one\ntwo\n\nthree");
    expect(htmlToMarkdown("").source).toBe("");
  });

  it("keeps who is mentioned, and tells two people of one name apart", () => {
    const html = `<p>${an("1")} and ${an("2")}, ${an("1")} again</p>`;
    const { source, mentions } = htmlToMarkdown(html);
    expect(source).toBe("@An and @An (2), @An again");
    expect(markdownToHtml(source, false, mentions)).toBe(html);
  });
});

describe("Mentions in Markdown (T-1048)", () => {
  const mentions = new Map([["An", { id: "1", label: "An" }], ["An Bình", { id: "2", label: "An Bình" }], ["R&D <x>", { id: "team", label: "R&D <x>" }]]);
  const html = (source: string) => markdownToHtml(source, false, mentions);
  it("mentions the people chosen, wherever they stand, and nobody else", () => {
    expect(html("**@An** (@An Bình)")).toBe(`<p><strong>${an("1")}</strong> (${an("2", "An Bình")})</p>`);
    expect(html("- @An\n\n| @An |\n| --- |\n| x |")).toContain(`<li>${an("1")}</li>`);
    expect(html("@Anna a@An @Bo")).toBe("<p>@Anna a@An @Bo</p>");
    expect(html("`@An`")).toBe("<p><code>@An</code></p>");
    expect(html("[page](https://x.example/?q=@An)")).toBe('<p><a href="https://x.example/?q=@An">page</a></p>');
    expect(html("@R&D <x>")).toBe('<p><span data-type="mention" data-id="team">@R&amp;D &lt;x&gt;</span></p>');
    expect(html("\u00010\u0001 \u00000\u0000")).toBe("<p>0 0</p>");
  });
});
