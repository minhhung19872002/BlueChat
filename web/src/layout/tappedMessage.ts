/**
 * On a touch screen a tap on a message or a post shows its buttons (T-922). They take room, so showing or hiding them while the finger is
 * still down, as focus did, moved what was being tapped: the first tap on a button inside a message was lost (BUG-217). The mark
 * changes with the click instead, once what it hit is settled.
 */
export function markTappedMessage(root: Document): () => void {
  const onClick = (event: Event) => {
    const hit = event.target instanceof Element ? event.target.closest(".bc-chat-message, .bc-post-message") : null;
    for (const marked of root.querySelectorAll("[data-tapped]")) if (marked !== hit) marked.removeAttribute("data-tapped");
    hit?.setAttribute("data-tapped", "");
  };
  // Before the page's own handlers, which may take the clicked element away.
  root.addEventListener("click", onClick, true);
  return () => root.removeEventListener("click", onClick, true);
}
