export interface ChildWindow { win: Window; root: HTMLElement }

/**
 * An empty window that this page draws into (a React portal), with this page's styles, theme and language; null when the browser
 * refuses one. It loads nothing and has no connection of its own. The same name again gives the same window, emptied.
 */
export function openChildWindow(name: string, title: string, className: string, width: number, height: number): ChildWindow | null {
  const win = window.open("", name, `popup,width=${width},height=${height}`);
  return !win || win.closed ? null : { win, root: dressWindow(win, title, className) };
}

/** Gives an empty window this page's styles, theme and language, and the element to draw into. */
export function dressWindow(win: Window, title: string, className: string): HTMLElement {
  win.document.title = title;
  for (const attribute of ["lang", "dir", "style", "data-theme"]) {
    const value = document.documentElement.getAttribute(attribute);
    if (value !== null) win.document.documentElement.setAttribute(attribute, value);
  }
  win.document.head.querySelectorAll("style, link").forEach((node) => node.remove());
  for (const node of Array.from(document.querySelectorAll("style, link[rel='stylesheet']"))) {
    const copy = node.cloneNode(true) as HTMLElement;
    // The new window is about:blank: stylesheet links go there by their full address.
    if (node instanceof HTMLLinkElement) copy.setAttribute("href", node.href);
    win.document.head.appendChild(copy);
  }
  win.document.body.innerHTML = "";
  win.document.body.className = className;
  const root = win.document.createElement("div");
  win.document.body.appendChild(root);
  return root;
}

/** Calls back once the window is closed, or its page goes away (a reload empties it). Returns the way to stop watching. */
export function watchChildWindow({ win }: ChildWindow, gone: () => void): () => void {
  win.addEventListener("pagehide", gone);
  const timer = window.setInterval(() => { if (win.closed) gone(); }, 500);
  return () => { win.removeEventListener("pagehide", gone); window.clearInterval(timer); };
}
