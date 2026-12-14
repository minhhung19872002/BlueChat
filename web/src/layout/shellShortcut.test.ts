import { describe, expect, it } from "vitest";
import { shellShortcut } from "./AppShell";

const key = (over: Partial<KeyboardEvent>) => ({ ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, key: "", code: "", ...over });

describe("shell shortcuts", () => {
  it("opens the list, the search box, /goto and the settings (T-407)", () => {
    expect(shellShortcut(key({ ctrlKey: true, key: "." }))).toBe("shortcuts");
    expect(shellShortcut(key({ altKey: true, key: "/", code: "Slash" }))).toBe("shortcuts");
    expect(shellShortcut(key({ ctrlKey: true, key: "e", code: "KeyE" }))).toBe("search");
    expect(shellShortcut(key({ ctrlKey: true, key: "g", code: "KeyG" }))).toBe("goto");
    expect(shellShortcut(key({ metaKey: true, key: "g", code: "KeyG" }))).toBe("goto");
    expect(shellShortcut(key({ ctrlKey: true, key: "," }))).toBe("settings");
    expect(shellShortcut(key({ ctrlKey: true, shiftKey: true, key: "G", code: "KeyG" }))).toBeNull();
    // "Report a problem." Ctrl+Alt+Shift+R (T-409).
    expect(shellShortcut(key({ ctrlKey: true, altKey: true, shiftKey: true, key: "R", code: "KeyR" }))).toBe("feedback");
    expect(shellShortcut(key({ ctrlKey: true, altKey: true, key: "r", code: "KeyR" }))).toBeNull();
    // "Pin a window on top." Ctrl+Shift+T (T-410), acted on only in the desktop app.
    expect(shellShortcut(key({ ctrlKey: true, shiftKey: true, key: "T", code: "KeyT" }))).toBe("keepOnTop");
    // T-451: a new chat in its own window, in the desktop app only (a browser keeps Ctrl+Shift+N).
    expect(shellShortcut(key({ ctrlKey: true, shiftKey: true, key: "N", code: "KeyN" }), true)).toBe("newChatWindow");
    expect(shellShortcut(key({ ctrlKey: true, shiftKey: true, key: "N", code: "KeyN" }))).toBeNull();
    expect(shellShortcut(key({ key: "g", code: "KeyG" }))).toBeNull();
  });
  it("opens Help with F1 in the desktop app and Ctrl+F1 anywhere (T-422)", () => {
    const key = { ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, key: "F1", code: "F1" };
    expect(shellShortcut(key, true)).toBe("help");
    expect(shellShortcut(key, false)).toBeNull();
    expect(shellShortcut({ ...key, ctrlKey: true }, false)).toBe("help");
  });

});
