import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { App } from "antd";
import { afterEach, describe, expect, it, vi } from "vitest";
import { defaultSettings } from "../../api/types";
import { useSession } from "../../store/session";
import SettingsPage from "./SettingsPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); useSession.getState().clear(); });

describe("settings persistence", () => {
  it("disables further edits during a save and restores the previous settings on failure", async () => {
    let reject!: (error: Error) => void;
    const save = vi.fn(() => new Promise<typeof defaultSettings>((_resolve, fail) => { reject = fail; }));
    const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    fireEvent.click(screen.getByRole("radio", { name: "settings.themeDark" }));
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(useSession.getState().settings.theme).toBe("dark");
    await waitFor(() => expect((screen.getByRole("radio", { name: "settings.densityCompact" }) as HTMLInputElement).disabled).toBe(true));
    reject(new Error("offline"));
    await waitFor(() => expect(useSession.getState().settings.theme).toBe("light"));
    await waitFor(() => expect((screen.getByRole("radio", { name: "settings.densityCompact" }) as HTMLInputElement).disabled).toBe(false));
  });
});
