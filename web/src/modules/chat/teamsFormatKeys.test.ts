import { Editor } from "@tiptap/core";
import StarterKit from "@tiptap/starter-kit";
import { afterEach, describe, expect, it, vi } from "vitest";
import { teamsFormatKeys } from "./RichEditor";

let editor: Editor | null = null;
afterEach(() => { editor?.destroy(); editor = null; vi.unstubAllGlobals(); });

const make = (html: string) => {
  editor?.destroy(); // one test makes several: each left open went on working after the page was gone
  editor = new Editor({ element: document.createElement("div"), extensions: [StarterKit, teamsFormatKeys(() => "Link")], content: html });
  editor.commands.selectAll();
  return editor;
};
const press = (e: Editor, key: string, mods: { ctrl?: boolean; alt?: boolean; shift?: boolean }) =>
  e.view.dom.dispatchEvent(new KeyboardEvent("keydown", { key, ctrlKey: mods.ctrl ?? false, altKey: mods.alt ?? false, shiftKey: mods.shift ?? false, bubbles: true, cancelable: true }));

describe("message box formatting keys from the Compose list (T-419)", () => {
  it("strikes, quotes, codes and returns to a paragraph", () => {
    const e = make("<p>hello</p>");
    press(e, "x", { ctrl: true, alt: true });
    expect(e.getHTML()).toContain("<s>hello</s>");
    press(e, "c", { ctrl: true, shift: true });
    expect(e.getHTML()).toContain("<code>");
    const q = make("<p>quote me</p>");
    press(q, "4", { ctrl: true, alt: true });
    expect(q.getHTML()).toMatch(/^<blockquote>/);
    const b = make("<p>let x = 1</p>");
    press(b, "b", { ctrl: true, shift: true });
    expect(b.getHTML()).toMatch(/^<pre><code>/);
    const h = make("<h2>Title</h2>");
    press(h, "p", { ctrl: true, alt: true });
    expect(h.getHTML()).toMatch(/^<p>Title<\/p>/);
  });

  it("asks for a link with Ctrl+K and keeps only web and mail addresses", () => {
    vi.stubGlobal("prompt", vi.fn(() => "https://example.org"));
    const e = make("<p>site</p>");
    press(e, "k", { ctrl: true });
    expect(e.getHTML()).toContain('href="https://example.org"');
    vi.stubGlobal("prompt", vi.fn(() => "javascript:alert(1)"));
    const bad = make("<p>bad</p>");
    press(bad, "k", { ctrl: true });
    expect(bad.getHTML()).not.toContain("href");
  });
});
