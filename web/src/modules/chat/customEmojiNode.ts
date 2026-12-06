import { Node, mergeAttributes } from "@tiptap/core";

/**
 * An organisation emoji inside a message (T-062): <span data-type="emoji" data-id="custom:<id>">:name:</span>, one unit the
 * cursor steps over. In the box it reads as its name; messages show its image.
 */
export const CustomEmojiNode = Node.create({
  name: "customEmoji",
  group: "inline",
  inline: true,
  atom: true,
  selectable: false,
  addAttributes() {
    return {
      id: { default: null, parseHTML: (element) => element.getAttribute("data-id"), renderHTML: (attrs) => ({ "data-id": attrs.id as string }) },
      label: { default: ":emoji:", parseHTML: (element) => element.textContent ?? ":emoji:", renderHTML: () => ({}) },
    };
  },
  parseHTML() {
    return [{ tag: "span[data-type=\"emoji\"]" }];
  },
  renderHTML({ node, HTMLAttributes }) {
    return ["span", mergeAttributes({ "data-type": "emoji", class: "bc-inline-emoji" }, HTMLAttributes), node.attrs.label as string];
  },
  renderText({ node }) {
    return node.attrs.label as string;
  },
});
