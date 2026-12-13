/**
 * Moving between the big parts of the window (T-413; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14:
 * "Go to next section." Ctrl+F6, "Go to previous section." Ctrl+Shift+F6): the top bar, the app bar, then each named list or pane of
 * the app open in the main area (or the main area itself when it has none).
 */
const FOCUSABLE = "a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex='-1']), [contenteditable='true']";

export function windowSections(doc: Document = document): HTMLElement[] {
  const top = [...doc.querySelectorAll<HTMLElement>(".bc-topbar, .bc-rail")];
  const main = doc.querySelector<HTMLElement>("#bc-main");
  if (!main) return top;
  const panes = [...main.querySelectorAll<HTMLElement>("aside[aria-label], section[aria-label]")]
    .filter((pane) => !pane.parentElement?.closest("aside[aria-label], section[aria-label]"));
  return [...top, ...(panes.length > 0 ? panes : [main])];
}

/** Where the focus lands in a section: what is chosen there, else the first thing that takes focus, else the section itself. */
function landing(section: HTMLElement): HTMLElement {
  const chosen = section.querySelector<HTMLElement>("[aria-current='page'], [aria-current='true'], [aria-selected='true']");
  if (chosen && chosen.matches(FOCUSABLE)) return chosen;
  const first = section.querySelector<HTMLElement>(FOCUSABLE);
  if (first) return first;
  if (!section.hasAttribute("tabindex")) section.setAttribute("tabindex", "-1");
  return section;
}

export function moveSection(direction: 1 | -1, doc: Document = document): HTMLElement | null {
  const sections = windowSections(doc);
  if (sections.length === 0) return null;
  const active = doc.activeElement;
  const at = sections.findIndex((section) => section === active || section.contains(active));
  // From outside every section, forwards starts at the first and backwards at the last.
  const from = at >= 0 ? at : direction === 1 ? -1 : sections.length;
  const next = sections[(from + direction + sections.length) % sections.length]!;
  const target = landing(next);
  target.focus();
  return target;
}

/** "Move focus to toast." Ctrl+Alt+T (T-415): the newest notification on screen, on its first button or link, else on itself. */
export function focusToast(doc: Document = document): HTMLElement | null {
  const notices = doc.querySelectorAll<HTMLElement>(".ant-notification-notice");
  const notice = notices[notices.length - 1];
  if (!notice) return null;
  const target = notice.querySelector<HTMLElement>(FOCUSABLE) ?? notice;
  if (target === notice && !notice.hasAttribute("tabindex")) notice.setAttribute("tabindex", "-1");
  target.focus();
  return target;
}
