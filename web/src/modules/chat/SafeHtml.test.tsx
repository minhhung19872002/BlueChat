import { describe, expect, it } from "vitest";
import { sanitizeMessageHtml } from "./SafeHtml";

describe("message html in the browser", () => {
  it("keeps formatting and mentions and colours code blocks", () => {
    const html = sanitizeMessageHtml('<p><strong>Hi</strong> <span data-type="mention" data-id="00000000-0000-7000-8000-000000000001">@Ann</span></p><pre><code class="language-javascript">const x = 1;</code></pre>');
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

  // The same kind of vectors as the server's corpus (MessageContentTests.XssVectors): the browser layer must hold on its own.
  const vectors = [
    "<script>alert(1)</script>hi",
    "<svg onload=alert(1)>hi</svg>",
    '<a href="  JaVaScRiPt:alert(1)">hi</a>',
    '<a href="&#106;avascript:alert(1)">hi</a>',
    '<a href="vbscript:msgbox(1)">hi</a>',
    '<a href="data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==">hi</a>',
    '<img src="x" srcset="javascript:alert(1)">hi',
    "<details open ontoggle=alert(1)>hi</details>",
    '<iframe src="https://evil.example"></iframe>hi',
    "<math><mtext><table><mglyph><style><img src=x onerror=alert(1)></style></mglyph></table></mtext></math>hi",
    '<noscript><p title="</noscript><img src=x onerror=alert(1)>">hi</p></noscript>',
    '<form action="https://evil.example"><input name=x></form>hi',
    "<template><img src=x onerror=alert(1)></template>hi",
  ];

  it.each(vectors)("neutralises %s", (vector) => {
    const container = document.createElement("div");
    container.innerHTML = sanitizeMessageHtml(vector);
    for (const element of container.querySelectorAll("*")) {
      expect(["script", "iframe", "img", "svg", "math", "form", "input", "template", "noscript", "style", "details"]).not.toContain(element.localName);
      for (const attribute of [...element.attributes]) {
        expect(attribute.name.startsWith("on")).toBe(false);
        expect(attribute.value.toLowerCase()).not.toMatch(/javascript:|vbscript:|data:/);
      }
    }
  });

  it("keeps mention markers on spans only and drops relative links", () => {
    const html = sanitizeMessageHtml('<a href="/api/v1/me" data-id="x" data-type="mention">a</a><a href="https://ok.example">b</a><span data-type="mention" data-id="00000000-0000-7000-8000-000000000001">@Ann</span>');
    const container = document.createElement("div");
    container.innerHTML = html;
    const links = container.querySelectorAll("a");
    expect(links[0]!.hasAttribute("href")).toBe(false);
    expect(links[0]!.hasAttribute("data-id")).toBe(false);
    expect(links[1]!.getAttribute("href")).toBe("https://ok.example");
    expect(container.querySelector("span")!.getAttribute("data-id")).toBe("00000000-0000-7000-8000-000000000001");
  });
});
