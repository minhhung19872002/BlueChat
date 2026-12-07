import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { App } from "antd";
import { afterEach, describe, expect, it, vi } from "vitest";
import { defaultSettings } from "../../api/types";
import { useSession } from "../../store/session";
import SettingsPage from "./SettingsPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
const { push } = vi.hoisted(() => ({ push: { supported: true, enablePush: vi.fn(), disablePush: vi.fn(), pushEnabled: vi.fn().mockResolvedValue(false) } }));
vi.mock("../../push/webPush", () => ({ pushSupported: () => push.supported, enablePush: push.enablePush, disablePush: push.disablePush, pushEnabled: push.pushEnabled }));
afterEach(() => { cleanup(); useSession.getState().clear(); });

describe("settings persistence", () => {
  it("lets a person unpin the organisation's apps, pin others and reorder their own when the policy allows (T-237)", async () => {
    const save = vi.fn((next: typeof defaultSettings) => Promise.resolve(next));
    const me = { userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings,
      appSetup: { pinnedApps: ["chat", "calls"], userPinning: true } };
    useSession.getState().setMe(me);
    const client = new QueryClient();
    const { unmount } = render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    fireEvent.click(screen.getAllByRole("button", { name: "settings.pin" })[0]!);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![0].pinnedApps).toEqual(["activity"]);
    await waitFor(() => expect(screen.getAllByRole("button", { name: "settings.unpin" })).toHaveLength(3));
    fireEvent.click(screen.getAllByRole("button", { name: "settings.unpin" })[0]!);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[1]![0].unpinnedApps).toEqual(["chat"]);
    unmount();
    useSession.getState().setMe({ ...me, appSetup: { pinnedApps: ["chat"], userPinning: false } });
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    expect(screen.queryByText("settings.appBar")).toBeNull();
  });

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

  it("opens at the notification settings when asked by /notifications (T-114)", () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    window.history.replaceState(null, "", "/settings#notifications");
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(scroll).toHaveBeenCalled();
    expect((scroll.mock.contexts[0] as HTMLElement).id).toBe("notifications");
    window.history.replaceState(null, "", "/");
  });

  it("offers the busy option only when the calling policy lets the person choose (T-233)", () => {
    const client = new QueryClient();
    const me = { userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings };
    useSession.getState().setMe(me);
    const { unmount } = render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(screen.queryByLabelText("settings.busyOnBusy")).toBeNull();
    unmount();
    useSession.getState().setMe({ ...me, chooseBusyOption: true });
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(screen.getByLabelText("settings.busyOnBusy")).toBeTruthy();
  });

  it("turns notifications on this device on and off, and says when the browser cannot", async () => {
    push.pushEnabled.mockResolvedValue(false);
    push.enablePush.mockResolvedValue(true);
    push.disablePush.mockResolvedValue(undefined);
    const client = new QueryClient();
    const view = render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    const toggle = screen.getByRole("switch", { name: "settings.push" });
    fireEvent.click(toggle);
    await waitFor(() => expect(push.enablePush).toHaveBeenCalled());
    await waitFor(() => expect(toggle.getAttribute("aria-checked")).toBe("true"));
    fireEvent.click(toggle);
    await waitFor(() => expect(push.disablePush).toHaveBeenCalled());
    view.unmount();
    push.supported = false;
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(screen.getByText("settings.pushUnsupported")).toBeTruthy();
    expect((screen.getByRole("switch", { name: "settings.push" }) as HTMLButtonElement).disabled).toBe(true);
  });
});
