import { TaskItem, TaskList } from "@tiptap/extension-list";

/**
 * Checklists of shared notes (T-982). The server keeps each item as <li data-type="taskItem" data-checked="…" data-id="…">; the id is how
 * one item is ticked without saving the page.
 */
export type Ticks = ReadonlyMap<string, boolean>;

const ITEMS = "li[data-type='taskItem']";

function parsed(html: string): HTMLTemplateElement {
  const template = document.createElement("template");
  template.innerHTML = html;
  return template;
}

function withoutTicks(template: HTMLTemplateElement): string {
  template.content.querySelectorAll(ITEMS).forEach((item) => item.setAttribute("data-checked", "false"));
  return template.innerHTML;
}

/** The items ticked or cleared between two saved versions; null when anything else changed too. */
export function tickChanges(before: string, after: string): Ticks | null {
  const [from, to] = [parsed(before), parsed(after)];
  const was = new Map([...from.content.querySelectorAll(ITEMS)].map((item) => [item.getAttribute("data-id"), item.getAttribute("data-checked")]));
  const changed = new Map<string, boolean>();
  for (const item of to.content.querySelectorAll(ITEMS)) {
    const id = item.getAttribute("data-id");
    if (id && was.get(id) !== item.getAttribute("data-checked")) changed.set(id, item.getAttribute("data-checked") === "true");
  }
  return withoutTicks(from) === withoutTicks(to) ? changed : null;
}

/** The page with those items ticked or cleared; items no longer in it are passed over. */
export function applyTicks(html: string, ticks: Ticks): string {
  if (ticks.size === 0) return html;
  const page = parsed(html);
  for (const item of page.content.querySelectorAll(ITEMS)) {
    const on = ticks.get(item.getAttribute("data-id") ?? "");
    if (on !== undefined) item.setAttribute("data-checked", String(on));
  }
  return page.innerHTML;
}

/** The editor's checklist, writing what the server stores: no form controls, and the item's id; a new item has none until it is saved. */
export function checklistExtensions(checkboxLabel: (text: string) => string) {
  return [
    TaskList,
    TaskItem.extend({
      addAttributes() {
        return {
          ...this.parent?.(),
          id: {
            default: null,
            keepOnSplit: false,
            parseHTML: (element: HTMLElement) => element.getAttribute("data-id"),
            renderHTML: (attributes: Record<string, unknown>) => (attributes.id ? { "data-id": attributes.id } : {}),
          },
        };
      },
      renderHTML({ HTMLAttributes }) {
        return ["li", { ...HTMLAttributes, "data-type": this.name }, 0];
      },
    }).configure({ nested: true, a11y: { checkboxLabel: (node) => checkboxLabel(node.firstChild?.textContent ?? "") } }),
  ];
}

/** What a read note adds for the eye and for plain-text copies is not part of its text when pasted back into an editor. */
export function withoutTaskMarks(html: string): string {
  const page = new DOMParser().parseFromString(html, "text/html");
  const marks = page.querySelectorAll(".bc-task-mark, .bc-task-box");
  if (marks.length === 0) return html;
  marks.forEach((mark) => mark.remove());
  return page.body.innerHTML;
}
