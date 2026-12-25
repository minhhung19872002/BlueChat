import { afterEach, describe, expect, it, vi } from "vitest";

/** The Web Locks rules this needs: one holder, a queue, stealing, giving up a wait. */
function fakeLocks() {
  type Asked = { run: () => unknown; reject: (e: unknown) => void };
  let holder: Asked | null = null;
  const queue: Asked[] = [];
  const next = () => {
    const asked = queue.shift() ?? null;
    holder = asked;
    if (asked) void Promise.resolve(asked.run()).then(() => { if (holder === asked) next(); });
  };
  return {
    request: (_name: string, options: { steal?: boolean; signal?: AbortSignal }, run: () => unknown) => new Promise((_resolve, reject) => {
      const asked = { run, reject };
      options.signal?.addEventListener("abort", () => { const at = queue.indexOf(asked); if (at >= 0) { queue.splice(at, 1); reject(new Error("aborted")); } });
      if (options.steal) { holder?.reject(new Error("stolen")); queue.unshift(asked); next(); } else { queue.push(asked); if (!holder) next(); }
    }),
  };
}

/** Each window has its own copy of the module and its own events. */
async function openWindow(popOut = false) {
  vi.resetModules();
  const voice = await import("./voice");
  const add = vi.spyOn(window, "addEventListener");
  const close = voice.shareVoice(popOut);
  const use = add.mock.calls.filter(([type]) => (type as string) === "focus").map(([, listener]) => listener as () => void);
  add.mockRestore();
  await settle();
  return { speaks: voice.speaks, close, use: async () => { use.forEach((listener) => listener()); await settle(); } };
}
const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

describe("which window speaks (BUG-236)", () => {
  afterEach(() => { vi.unstubAllGlobals(); delete (window as unknown as { chrome?: unknown }).chrome; });

  it("is the main window used last, then the next one when it closes, and a pop-out only when no main window is left", async () => {
    vi.stubGlobal("navigator", { locks: fakeLocks() });
    const first = await openWindow();
    const popped = await openWindow(true);
    const second = await openWindow();
    const now = () => [first, popped, second].map((w) => w.speaks());
    expect(now()).toEqual([true, false, false]);
    await second.use();
    expect(now()).toEqual([false, false, true]);
    await first.use();
    expect(now()).toEqual([true, false, false]);
    await popped.use();
    expect(now()).toEqual([true, false, false]);
    second.close();
    first.close();
    await settle();
    expect(popped.speaks()).toBe(true);
  });

  it("stays with a window that may play sound while another has not been clicked in yet", async () => {
    vi.stubGlobal("navigator", { locks: fakeLocks(), userActivation: { hasBeenActive: false } });
    const first = await openWindow();
    const second = await openWindow();
    await second.use();
    expect([first.speaks(), second.speaks()]).toEqual([true, false]);
  });

  it("is never a pop-out of the desktop app, and every window where the browser cannot choose", async () => {
    vi.stubGlobal("navigator", {});
    expect((await openWindow()).speaks()).toBe(true);
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: () => undefined, addEventListener: () => undefined } };
    expect((await openWindow(true)).speaks()).toBe(false);
  });
});
