import { getSchema } from "@tiptap/core";
import StarterKit from "@tiptap/starter-kit";
import { DOMParser as PmParser, DOMSerializer } from "@tiptap/pm/model";
import { describe, expect, it } from "vitest";
import { applyTicks, checklistExtensions, tickChanges, withoutTaskMarks } from "./checklist";
import { MentionNode, placeList } from "./RichEditor";
import { sanitizeMessageHtml } from "./SafeHtml";

const A = "11111111-1111-4111-8111-111111111111";
const B = "22222222-2222-4222-8222-222222222222";
const item = (id: string, text: string, on: boolean) => `<li data-type="taskItem" data-checked="${on}" data-id="${id}"><p>${text}</p></li>`;
const list = (a: boolean, b: boolean, text = "One") => `<p>Agenda</p><ul data-type="taskList">${item(A, text, a)}${item(B, "Two", b)}</ul>`;

describe("a note's checklist (T-982)", () => {
  it("tells ticks apart from other changes and carries them into text being written", () => {
    expect(tickChanges(list(false, true), list(true, true))).toEqual(new Map([[A, true]]));
    expect(tickChanges(list(false, true), list(true, true, "Changed"))).toBeNull();
    expect(applyTicks(list(false, false, "My words"), new Map([[A, true], ["gone", true]]))).toBe(list(true, false, "My words"));
  });

  it("goes through the editor as the server stores it", () => {
    const schema = getSchema([StarterKit, ...checklistExtensions((text) => text)]);
    const holder = document.createElement("div");
    holder.innerHTML = list(true, false);
    const doc = PmParser.fromSchema(schema).parse(holder);
    const out = document.createElement("div");
    out.append(DOMSerializer.fromSchema(schema).serializeFragment(doc.content));
    expect(out.isEqualNode(holder)).toBe(true);
    expect(out.querySelectorAll("input, label").length).toBe(0);
  });

  it("is shown in notes only, and only when well formed", () => {
    expect(sanitizeMessageHtml(list(true, false), true)).toBe(list(true, false));
    expect(sanitizeMessageHtml(list(true, false))).not.toMatch(/data-(type|checked|id)/);
    expect(sanitizeMessageHtml(`<li data-type="taskItem" data-id="x" data-checked="true">a</li><p data-type="taskList">b</p>`, true)).not.toMatch(/data-/);
  });

  it("leaves the mark for copies out when pasted back", () => {
    const copied = `<li data-type="taskItem" data-checked="true"><input class="bc-task-box" type="checkbox"><span class="bc-task-mark">☑ </span><p>One</p></li>`;
    expect(withoutTaskMarks(copied)).toBe(`<li data-type="taskItem" data-checked="true"><p>One</p></li>`);
  });
});

describe("a saved mention opened for editing (BUG-296)", () => {
  it("shows the person's name, not their id", () => {
    const schema = getSchema([StarterKit, MentionNode]);
    const holder = document.createElement("div");
    holder.innerHTML = `<p><span data-type="mention" data-id="${A}">@An Nguyễn</span> <span data-type="mention" data-id="everyone">@everyone</span></p>`;
    const doc = PmParser.fromSchema(schema).parse(holder);
    const out = document.createElement("div");
    out.append(DOMSerializer.fromSchema(schema).serializeFragment(doc.content));
    expect(out.textContent).toBe("@An Nguyễn @everyone");
  });
});

describe("the list of people under the caret (T-982)", () => {
  const phone = { width: 375, height: 812 };
  it("stays on a phone's screen", () => {
    expect(placeList({ left: 300, top: 100, bottom: 120 }, { width: 200, height: 150 }, phone)).toEqual({ left: 167, top: 124 });
    expect(placeList({ left: 20, top: 760, bottom: 780 }, { width: 200, height: 150 }, phone)).toEqual({ left: 20, top: 606 });
    expect(placeList({ left: 20, top: 100, bottom: 120 }, { width: 200, height: 150 }, phone)).toEqual({ left: 20, top: 124 });
  });
});
