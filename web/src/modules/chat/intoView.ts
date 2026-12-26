/**
 * For the ref of a menu that opens under its button inside a scrolling list: near the list's end the menu opened below the edge, with
 * only its first line showing (BUG-267). The list scrolls just far enough to show it whole.
 */
export const intoView = (menu: HTMLElement | null) => menu?.scrollIntoView?.({ block: "nearest" });
