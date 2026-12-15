import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); delete (window as unknown as { chrome?: unknown }).chrome; localStorage.clear(); });

const { DesktopAppCard } = await import("./SettingsPage");

describe("the Windows app's own settings (T-586, T-681)", () => {
  it("keeps on this device whether locking Windows turns the camera and mic off", () => {
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: vi.fn(), addEventListener: vi.fn(), removeEventListener: vi.fn() } };
    render(<DesktopAppCard />);
    const toggle = screen.getByRole("switch", { name: "settings.lockOff" });
    expect(toggle.getAttribute("aria-checked")).toBe("false");
    fireEvent.click(toggle);
    expect(localStorage.getItem("bc.desktop.lockOff")).toBe("on");
    fireEvent.click(toggle);
    expect(localStorage.getItem("bc.desktop.lockOff")).toBeNull();
  });
});
