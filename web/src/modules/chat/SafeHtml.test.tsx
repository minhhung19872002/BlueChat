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

  it("keeps the mark of a team, channel or tag mention, and of nothing else (BUG-366)", () => {
    const tag = "tag:00000000-0000-7000-8000-000000000001";
    const html = sanitizeMessageHtml(["team", "channel", tag, "tag:x", "channels"].map((id) => `<span data-type="mention" data-id="${id}">@${id}</span>`).join(""));
    const holder = document.createElement("div");
    holder.innerHTML = html;
    expect([...holder.querySelectorAll("[data-type='mention']")].map((span) => span.getAttribute("data-id"))).toEqual(["team", "channel", tag]);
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

  it("keeps what the server produces: new-tab links, table spans, list starts, editor colours and sizes", () => {
    const container = document.createElement("div");
    container.innerHTML = sanitizeMessageHtml('<a href="https://x.example" target="_blank" rel="noopener noreferrer nofollow">x</a>'
      + '<table><tr><td colspan="2" rowspan="3">c</td></tr></table><ol start="5"><li>five</li></ol>'
      + '<span style="color: rgba(204, 0, 0, 1); font-size: 20px">big</span><span style="color: #c00; background-color: rgb(1,2,3)">c</span>');
    const link = container.querySelector("a")!;
    expect(link.getAttribute("target")).toBe("_blank");
    expect(link.getAttribute("rel")).toContain("noopener");
    expect(container.querySelector("td")!.getAttribute("colspan")).toBe("2");
    expect(container.querySelector("ol")!.getAttribute("start")).toBe("5");
    const spans = container.querySelectorAll("span");
    expect(spans[0]!.getAttribute("style")).toContain("font-size: 20px");
    expect(spans[0]!.getAttribute("style")).toContain("rgba(204, 0, 0, 1)");
    expect(spans[1]!.getAttribute("style")).toContain("#c00");
  });

  it("drops sizes that could cover the thread and links that would replace BlueChat", () => {
    const container = document.createElement("div");
    container.innerHTML = sanitizeMessageHtml('<span style="font-size: 9999px; color: red">x</span><a href="https://x.example" target="_self">y</a>');
    expect(container.querySelector("span")!.getAttribute("style")).toBe("color: red");
    expect(container.querySelector("a")!.getAttribute("target")).toBe("_blank");
  });
});
