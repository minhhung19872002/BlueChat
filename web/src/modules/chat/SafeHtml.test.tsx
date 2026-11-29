import { describe, expect, it } from "vitest";
import { sanitizeMessageHtml } from "./SafeHtml";

describe("message html in the browser", () => {
  it("keeps formatting and mentions and colours code blocks", () => {
    const html = sanitizeMessageHtml('<p><strong>Hi</strong> <span data-type="mention" data-id="u1">@Ann</span></p><pre><code class="language-javascript">const x = 1;</code></pre>');
    expect(html).toContain("<strong>Hi</strong>");
    expect(html).toContain('data-type="mention"');
    expect(html).toContain('class="hljs-keyword"');
    expect(html).toContain("const");
  });

  it("removes anything the server should already have removed", () => {
    const html = sanitizeMessageHtml('<img src=x onerror="alert(1)"><a href="javascript:alert(1)">x</a><script>alert(1)</script><p onclick="x()">ok</p>');
    expect(html).not.toMatch(/<img|onerror|javascript:|<script|onclick/i);
    expect(html).toContain("<p>ok</p>");
  });
});
