import { describe, expect, it } from "vitest";
import { markdownToHtml } from "./markdownHtml";

describe("Markdown to message HTML (T-852)", () => {
  it("turns the usual Markdown into the message's own markup", () => {
    expect(markdownToHtml("# Plan\n#### Small")).toBe("<h1>Plan</h1><h3>Small</h3>");
    expect(markdownToHtml("**bold** *it* _it_ ~~gone~~ `x<y`")).toBe("<p><strong>bold</strong> <em>it</em> <em>it</em> <s>gone</s> <code>x&lt;y</code></p>");
    expect(markdownToHtml("- a\n- b\n\n1. one\n2. two")).toBe("<ul><li>a</li><li>b</li></ul><ol><li>one</li><li>two</li></ol>");
    expect(markdownToHtml("> quoted\n> more")).toBe("<blockquote><p>quoted<br>more</p></blockquote>");
    expect(markdownToHtml("```TS\nconst a = <b>;\n```")).toBe('<pre><code class="language-ts">const a = &lt;b&gt;;</code></pre>');
    expect(markdownToHtml("| A | B |\n|---|---|\n| 1 | 2 |")).toBe("<table><thead><tr><th>A</th><th>B</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>");
    expect(markdownToHtml("[site](https://example.com) [bad](javascript:alert(1))")).toBe('<p><a href="https://example.com">site</a> [bad](javascript:alert(1))</p>');
    expect(markdownToHtml("one\ntwo\n\n---")).toBe("<p>one<br>two</p><hr>");
  });

  it("keeps lists inside lists, shows tasks as boxes and pictures as links (T-928)", () => {
    expect(markdownToHtml("- a\n  - b\n    1. c\n- d")).toBe("<ul><li>a<ul><li>b<ol><li>c</li></ol></li></ul></li><li>d</li></ul>");
    expect(markdownToHtml("- [ ] open\n- [x] done")).toBe("<ul><li>☐ open</li><li>☑ done</li></ul>");
    expect(markdownToHtml("1. a\n- b")).toBe("<ol><li>a</li></ol><ul><li>b</li></ul>");
    expect(markdownToHtml("![logo](https://example.com/a.png)")).toBe('<p><a href="https://example.com/a.png">logo</a></p>');
    expect(markdownToHtml("one\ntwo", true)).toBe("<p>one two</p>");
  });

  it("never lets typed markup through", () => {
    expect(markdownToHtml('<img src=x onerror="a()">')).toBe("<p>&lt;img src=x onerror=&quot;a()&quot;&gt;</p>");
  });
});
