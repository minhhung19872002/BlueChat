import { afterEach, describe, expect, it, vi } from "vitest";
import { diagnosticReport, downloadDiagnostics, recordApiFailure, startDiagnostics } from "./diagnostics";
import { shellShortcut } from "./layout/AppShell";

describe("diagnostic logs (T-461)", () => {
  afterEach(() => vi.restoreAllMocks());

  it("keeps page errors, unhandled failures and failed API calls, never a query string", () => {
    startDiagnostics();
    window.dispatchEvent(new ErrorEvent("error", { message: "boom", filename: "app.js", lineno: 3, colno: 7 }));
    const rejection = new Event("unhandledrejection") as Event & { reason: unknown };
    rejection.reason = new TypeError("nope");
    window.dispatchEvent(rejection);
    recordApiFailure("GET", "/api/v1/search?q=secret words", 500, "internal");
    const texts = diagnosticReport().entries.map((e) => `${e.kind} ${e.text}`);
    expect(texts).toContain("error boom (app.js:3:7)");
    expect(texts).toContain("rejection TypeError: nope");
    expect(texts).toContain("api GET /api/v1/search → 500 internal");
    expect(texts.join(" ")).not.toContain("secret");
  });

  it("keeps the last 200 only", () => {
    for (let i = 0; i < 250; i++) recordApiFailure("GET", `/api/v1/x/${i}`, 503, "busy");
    const entries = diagnosticReport().entries;
    expect(entries).toHaveLength(200);
    expect(entries.at(-1)!.text).toContain("/x/249");
  });

  it("saves them as a JSON file, from Ctrl+Alt+Shift+1", () => {
    expect(shellShortcut({ ctrlKey: true, metaKey: false, altKey: true, shiftKey: true, key: "!", code: "Digit1" })).toBe("diagnostics");
    expect(shellShortcut({ ctrlKey: true, metaKey: false, altKey: false, shiftKey: true, key: "!", code: "Digit1" })).not.toBe("diagnostics");
    URL.createObjectURL = vi.fn(() => "blob:report");
    URL.revokeObjectURL = vi.fn();
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (this: HTMLAnchorElement) {
      expect(this.download).toBe("bluechat-diagnostics-2026-12-14T03-00-00-000Z.json");
      expect(this.href).toBe("blob:report");
    });
    downloadDiagnostics(new Date("2026-12-14T03:00:00Z"));
    expect(click).toHaveBeenCalledTimes(1);
  });
});
