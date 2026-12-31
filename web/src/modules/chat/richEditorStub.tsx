// Test-only stand-in for RichEditor. ProseMirror needs layout APIs that jsdom lacks, so component tests swap the editor
// for a textarea with the same props and handle; the real editor is exercised in the browser (e2e/rich-editor.spec.ts).
// Usage in a test file: vi.mock("./RichEditor", () => import("./richEditorStub"));
import { forwardRef, useImperativeHandle, useRef, useState } from "react";
import type { RichEditorHandle } from "./RichEditor";
import { applyTicks, tickChanges } from "./checklist";

interface StubProps {
  label: string;
  initialHtml?: string;
  onChange: (html: string, text: string) => void;
  onSubmit?: () => void;
  enterSends?: boolean;
  autoFocus?: boolean;
}

function merged(before: string, after: string, mine: string): string {
  if (mine === before || mine === after) return after;
  const ticks = tickChanges(before, after);
  return ticks ? applyTicks(mine, ticks) : `${mine}${after}`;
}

export const RichEditor = forwardRef<RichEditorHandle, StubProps>(function RichEditorStub({ label, initialHtml = "", onChange, onSubmit, enterSends = false, autoFocus }, ref) {
  const [value, setValue] = useState(initialHtml);
  const area = useRef<HTMLTextAreaElement>(null);
  const now = useRef(value);
  now.current = value;
  const put = (next: string) => { setValue(next); onChange(next, next); };
  useImperativeHandle(ref, () => ({
    take: () => { const kept = value; put(""); return () => put(now.current ? `${kept}\n${now.current}` : kept); },
    insertText: (text) => setValue((current) => { onChange(current + text, current + text); return current + text; }),
    // The real node is exercised in the browser; here it becomes the HTML the server receives.
    insertCustomEmoji: (key, name) => setValue((current) => {
      const html = `${current}<span data-type="emoji" data-id="${key}">:${name}:</span>`;
      onChange(html, `${current}:${name}:`);
      return html;
    }),
    clear: () => setValue(""),
    insertContacts: (people) => setValue((current) => {
      const html = current + people.map((person) => `<span data-type="contact" data-id="${person.id}">${person.label}</span>`).join(", ");
      onChange(html, current + people.map((person) => person.label).join(", "));
      return html;
    }),
    // The real merge has its own test (noteMerge.test.ts): here a text not touched becomes theirs, ticks are taken along, and other words follow mine.
    merge: (before, after) => { const next = merged(before, after, now.current); if (next !== now.current) { now.current = next; put(next); } return true; },
    merger: () => merged,
    focus: () => area.current?.focus(),
    codeBlock: () => setValue((current) => { const html = `<pre><code>${current}</code></pre>`; onChange(html, current); return html; }),
  }));
  return <textarea ref={area} autoFocus={autoFocus} aria-label={label} value={value} onChange={(event) => { setValue(event.target.value); onChange(event.target.value, event.target.value); }}
    onKeyDown={(event) => { if (event.key === "Enter" && (event.ctrlKey || (enterSends && !event.shiftKey))) { event.preventDefault(); onSubmit?.(); } }} />;
});
