import { Node, mergeAttributes } from "@tiptap/core";

/**
 * A shared contact inside a message (T-750): <span data-type="contact" data-id="<user id>">Name</span>, one unit the cursor steps over.
 * Unlike a mention it notifies no one; readers open the person's profile card from it.
 */
export const ContactNode = Node.create({
  name: "contact",
  group: "inline",
  inline: true,
  atom: true,
  selectable: false,
  addAttributes() {
    return {
      id: { default: null, parseHTML: (element) => element.getAttribute("data-id"), renderHTML: (attrs) => ({ "data-id": attrs.id as string }) },
      label: { default: "", parseHTML: (element) => element.textContent ?? "", renderHTML: () => ({}) },
    };
  },
  parseHTML() {
    return [{ tag: "span[data-type=\"contact\"]" }];
  },
  renderHTML({ node, HTMLAttributes }) {
    return ["span", mergeAttributes({ "data-type": "contact", class: "bc-contact-chip" }, HTMLAttributes), node.attrs.label as string];
  },
  renderText({ node }) {
    return node.attrs.label as string;
  },
});
