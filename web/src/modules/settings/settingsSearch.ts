/**
 * The settings search box (T-584; Microsoft Support "Change settings in Microsoft Teams", read 2026-12-15: "Quickly find what you need by
 * entering category, title, or description keywords in the settings search box."). Works on what the page shows, so every card and
 * setting is found by the words the reader sees, in their language: a card whose title matches shows whole; otherwise only its settings
 * that match. Case and accents do not matter. Returns how many cards are left.
 */
export function filterSettings(root: HTMLElement | null, query: string): number {
  if (!root) return 0;
  const words = fold(query).split(/\s+/).filter(Boolean);
  const matches = (element: Element) => { const text = fold(element.textContent ?? ""); return words.every((word) => text.includes(word)); };
  let shown = 0;
  const cards = [...root.querySelectorAll<HTMLElement>(".ant-card")].filter((card) => !card.parentElement?.closest(".ant-card"));
  for (const card of cards) {
    const items = [...card.querySelectorAll<HTMLElement>(".ant-form-item")];
    const title = card.querySelector(".ant-card-head");
    const whole = words.length === 0 || (title !== null && matches(title));
    let any = whole;
    for (const item of items) {
      const show = whole || matches(item);
      item.style.display = show ? "" : "none";
      any ||= show;
    }
    // A card without separate settings (a list, a button) is found by any of its words.
    if (!any && items.length === 0) any = matches(card);
    card.style.display = any ? "" : "none";
    if (any) shown += 1;
  }
  return shown;
}

export function fold(text: string): string {
  return text.normalize("NFD").replace(/[̀-ͯ]/g, "").replace(/đ/gi, "d").toLowerCase();
}
