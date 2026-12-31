import { getSchema } from "@tiptap/core";
import { TableKit } from "@tiptap/extension-table";
import { DOMParser, DOMSerializer, type Node } from "@tiptap/pm/model";
import StarterKit from "@tiptap/starter-kit";
import { describe, expect, it } from "vitest";
import { checklistExtensions } from "./checklist";
import { mergeNotes } from "./noteMerge";

const schema = getSchema([StarterKit, TableKit, ...checklistExtensions((text) => text)]);
const read = (html: string): Node => {
  const box = document.createElement("div");
  box.innerHTML = html;
  return DOMParser.fromSchema(schema).parse(box);
};
const write = (node: Node) => {
  const box = document.createElement("div");
  box.append(DOMSerializer.fromSchema(schema).serializeFragment(node.content));
  return box.innerHTML;
};
const merge = (base: string, theirs: string, mine: string) => {
  const merged = mergeNotes(read(base), read(theirs), read(mine));
  merged.check();
  return write(merged);
};
const item = (text: string, id: string | null, done = false) => `<li data-checked="${done}"${id ? ` data-id="${id}"` : ""} data-type="taskItem"><p>${text}</p></li>`;
const list = (...items: string[]) => `<ul data-type="taskList">${items.join("")}</ul>`;

describe("two people writing one page (T-1041)", () => {
  it("keeps both people's words, in different paragraphs, in one, and at one place", () => {
    expect(merge("<p>One</p><p>Two</p>", "<p>One and a half</p><p>Two</p>", "<p>One</p><p>Two more</p>")).toBe("<p>One and a half</p><p>Two more</p>");
    expect(merge("<p>We meet on Monday in Hanoi</p>", "<p>We meet on Tuesday in Hanoi</p>", "<p>We meet on Monday in Hanoi at nine</p>")).toBe("<p>We meet on Tuesday in Hanoi at nine</p>");
    expect(merge("<p>Plan</p>", "<p>Plan B</p>", "<p>Plan A</p>")).toBe("<p>Plan A B</p>");
    expect(merge("<p>Agenda</p>", "<p>Agenda</p><p>Budget</p>", "<p>Agenda</p><p>Hiring</p>")).toBe("<p>Agenda</p><p>Hiring</p><p>Budget</p>");
    expect(merge("<p></p>", "<p>Theirs</p>", "<p>Mine</p>")).toContain("Mine");
  });

  it("does not delete words I am changing, and takes one change made by both once", () => {
    expect(merge("<p>Keep</p><p>Draft</p>", "<p>Keep</p>", "<p>Keep</p><p>Draft with more</p>")).toContain("Draft with more");
    expect(merge("<p>Call An</p>", "<p>Call Binh</p>", "<p>Call Binh</p>")).toBe("<p>Call Binh</p>");
  });

  it("merges formatting, headings, ticks and the ids given to new items without touching my words", () => {
    expect(merge("<p>Ship it soon</p>", "<p>Ship <strong>it</strong> soon</p>", "<p>Ship it very soon</p>")).toBe("<p>Ship <strong>it</strong> very soon</p>");
    expect(merge("<p>Goals</p>", "<h2>Goals</h2>", "<p>Goals for May</p>")).toBe("<h2>Goals for May</h2>");
    expect(merge(list(item("One", "a"), item("Two", null)), list(item("One", "a", true), item("Two", "b")), list(item("One", "a"), item("Two today", null))))
      .toBe(list(item("One", "a", true), item("Two today", "b")));
  });

  it("lets one split a paragraph or add an item where the other writes", () => {
    expect(merge("<p>First. Second.</p>", "<p>First.</p><p>Second.</p>", "<p>First. Second. Third.</p>").replace(/<p> /g, "<p>")).toBe("<p>First.</p><p>Second. Third.</p>");
    expect(merge(list(item("One", "a")), list(item("One", "a"), item("Two", "b")), list(item("One now", "a")))).toBe(list(item("One now", "a"), item("Two", "b")));
  });

  it("gives their page exactly when I wrote nothing, mine when they wrote nothing, and loses no new word of either", () => {
    // A fixed sequence, so that a failure is found again.
    let seed = 20261231;
    const next = (below: number) => { seed = (seed * 1103515245 + 12345) % 2147483648; return Math.floor(seed / 65536) % below; };
    let word = 0;
    const paragraph = (words: string[]) => { const text = words.join(" "); return next(6) === 0 ? `<h2>${text}</h2>` : next(5) === 0 ? `<p><strong>${text}</strong></p>` : `<p>${text}</p>`; };
    const page = (blocks: string[][]) => blocks.map((words, index) => index % 4 === 3 ? list(...words.map((w) => item(w, null))) : index % 5 === 4
      ? `<table><tbody><tr><td><p>${words.join(" ")}</p></td><td><p>x</p></td></tr></tbody></table>` : paragraph(words)).join("");
    for (let round = 0; round < 150; round++) {
      const blocks = Array.from({ length: 1 + next(7) }, () => Array.from({ length: 1 + next(6) }, () => ["an", "binh", "chi", "dung", "lan"][next(5)]!));
      const change = (who: string) => {
        const copy = blocks.map((words) => [...words]);
        const added: string[] = [];
        for (let step = 0; step <= next(3); step++) {
          const block = copy[next(copy.length)]!;
          const fresh = `${who}${++word}q`;
          const what = next(5);
          if (what === 0 && copy.length > 1 && step === 0) copy.splice(next(copy.length), 1);
          else if (what === 1) { copy.splice(next(copy.length + 1), 0, [fresh]); added.push(fresh); }
          else if (what === 2 && block.length > 1 && step === 0) block.splice(next(block.length), 1);
          else { block.splice(next(block.length + 1), 0, fresh); added.push(fresh); }
        }
        return { html: page(copy), added };
      };
      const [base, theirs, mine] = [page(blocks), change("t"), change("m")];
      expect(merge(base, theirs.html, base)).toBe(write(read(theirs.html)));
      expect(merge(base, base, mine.html)).toBe(write(read(mine.html)));
      const both = merge(base, theirs.html, mine.html);
      for (const fresh of [...theirs.added, ...mine.added]) expect(both, `round ${round}: ${base} | ${theirs.html} | ${mine.html}`).toContain(fresh);
    }
  });
});
