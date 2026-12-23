import { describe, expect, it } from "vitest";
import { sanitizeMessageHtml } from "./SafeHtml";

// Fuzz of the browser layer (spec §12), the same shape as MessageContentTests.Random_markup_never_yields_anything_dangerous on
// the server: random mixes of tags, attributes, protocols, entities and broken nesting, repeatable by the seed.
const tags = ["p", "a", "img", "svg", "math", "script", "style", "iframe", "span", "code", "pre", "table", "td", "noscript", "template",
  "textarea", "details", "object", "form", "base", "meta", "mglyph", "use", "xmp", "title"];
const attributes = ["href", "src", "srcset", "style", "onerror", "onload", "onclick", "data-type", "data-id", "class", "title", "formaction",
  "xlink:href", "background", "action", "ontoggle"];
const values = ["javascript:alert(1)", " jAvAsCrIpT:alert(1)", "&#106;avascript:alert(1)", "java\tscript:alert(1)", "vbscript:x",
  "data:text/html,<script>alert(1)</script>", "url(javascript:alert(1))", "expression(alert(1))", "font-size: 9999px", "font-size:100vw; color:red", "mention", "language-js",
  "https://ok.example", "/api/v1/me", "\"><img src=x onerror=alert(1)>", "</p><script>alert(1)</script>"];
const forbiddenElements = new Set(["script", "style", "iframe", "img", "svg", "math", "object", "form", "base", "meta", "template", "noscript"]);

/** Small deterministic generator (mulberry32), so a failure can be replayed. */
function generator(seed: number) {
  let state = seed;
  return (limit: number) => {
    state = (state + 0x6d2b79f5) | 0;
    let value = Math.imul(state ^ (state >>> 15), 1 | state);
    value ^= value + Math.imul(value ^ (value >>> 7), 61 | value);
    return (((value ^ (value >>> 14)) >>> 0) / 4294967296) * limit | 0;
  };
}

describe("browser sanitiser fuzz", () => {
  it("never lets anything dangerous through", () => {
    const next = generator(20261129);
    const problems: string[] = [];
    for (let round = 0; round < 3000; round++) {
      let html = "";
      for (let piece = next(7) + 1; piece > 0; piece--) {
        const tag = tags[next(tags.length)]!;
        html += `<${tag}`;
        for (let count = next(3); count > 0; count--) html += ` ${attributes[next(attributes.length)]}="${values[next(values.length)]}"`;
        html += `>${next(3) === 0 ? "<script>alert(1)</script>" : "text"}`;
        if (next(3) !== 0) html += `</${tags[next(tags.length)]}>`;
      }

      const container = document.createElement("div");
      container.innerHTML = sanitizeMessageHtml(html);
      for (const element of container.querySelectorAll("*")) {
        const attributeProblem = [...element.attributes].some((attribute) => attribute.name.startsWith("on")
          || /javascript:|vbscript:|data:|expression\(|url\(/i.test(attribute.value));
        const misplaced = (element.localName !== "span" && (element.hasAttribute("data-id") || element.hasAttribute("data-type")))
          || (element.localName !== "a" && element.hasAttribute("href"))
          || /font-size:\s*(?!12px|20px)/.test(element.getAttribute("style") ?? "")
          || (element.localName === "a" && element.hasAttribute("href") && !/^(?:https?:|mailto:)/i.test(element.getAttribute("href")!));
        if (forbiddenElements.has(element.localName) || attributeProblem || misplaced) {
          problems.push(`${html} => ${container.innerHTML}`);
          break;
        }
      }
    }

    expect(problems).toEqual([]);
  }, 300_000); // 3000 rounds of parsing take a few seconds, minutes when other builds take the whole machine.
});
