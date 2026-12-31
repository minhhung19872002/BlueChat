import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { App } from "antd";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { defaultSettings } from "../../api/types";
import { api } from "../../api/client";
import { useSession } from "../../store/session";
import SettingsPage from "./SettingsPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
const { push } = vi.hoisted(() => ({ push: { supported: true, enablePush: vi.fn(), disablePush: vi.fn(), pushEnabled: vi.fn().mockResolvedValue(false) } }));
vi.mock("../../push/webPush", () => ({ pushSupported: () => push.supported, enablePush: push.enablePush, disablePush: push.disablePush, pushEnabled: push.pushEnabled }));
afterEach(() => { cleanup(); useSession.getState().clear(); });
beforeEach(() => { vi.spyOn(api, "notifyingApps").mockResolvedValue([]); vi.spyOn(api, "teams").mockResolvedValue([]); });

// The first render of the whole page takes about 2.4 s on an idle machine (antd's first styles); with the full suite running in
// parallel it passed the default 5 s once (BUG-151), so these tests get 20 s.
describe("settings persistence", () => {
  it("lets a person unpin the organisation's apps, pin others and reorder their own when the policy allows (T-237)", async () => {
    const save = vi.fn((next: typeof defaultSettings) => Promise.resolve(next));
    const me = { userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings,
      appSetup: { pinnedApps: ["chat", "calls"], userPinning: true } };
    useSession.getState().setMe(me);
    const client = new QueryClient();
    const { unmount } = render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    // Looked for in its own card: asking the whole page for roles takes seconds each time.
    const bar = () => within(screen.getByText("settings.appBar").closest<HTMLElement>(".ant-card")!);
    fireEvent.click(bar().getAllByRole("button", { name: "settings.pin" })[0]!);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![0].pinnedApps).toEqual(["activity"]);
    await waitFor(() => expect(bar().getAllByRole("button", { name: "settings.unpin" })).toHaveLength(3));
    fireEvent.click(bar().getAllByRole("button", { name: "settings.unpin" })[0]!);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[1]![0].unpinnedApps).toEqual(["chat"]);
    unmount();
    useSession.getState().setMe({ ...me, appSetup: { pinnedApps: ["chat"], userPinning: false } });
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    expect(screen.queryByText("settings.appBar")).toBeNull();
  }, 60_000); // The first drawing of the whole page takes most of the usual limit on a busy machine.

  it("follows my policy's Include attendees in the report: never, or opted in only when I chose it (T-800)", async () => {
    const me = { userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [],
      settings: { ...defaultSettings, identifyInAttendance: true }, attendanceTracking: "Never" as const };
    useSession.getState().setMe(me);
    const { unmount } = render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    const never = document.getElementById("bc-attendance-identity")!;
    expect([never.getAttribute("aria-checked"), (never as HTMLButtonElement).disabled]).toEqual(["false", true]);
    expect(screen.getByText("settings.identifyInAttendanceNever")).toBeTruthy();
    unmount();
    useSession.getState().setMe({ ...me, settings: { ...defaultSettings, identifyInAttendance: undefined }, attendanceTracking: "DisabledUserOverride" });
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    const optIn = document.getElementById("bc-attendance-identity")!;
    expect([optIn.getAttribute("aria-checked"), (optIn as HTMLButtonElement).disabled]).toEqual(["false", false]);
  });

  it("finds settings by their words and says when none match (T-584)", async () => {
    useSession.getState().setMe({ userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings });
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    const box = screen.getByRole("searchbox", { name: "settings.search" });
    fireEvent.change(box, { target: { value: "settings.urgentSound" } });
    await waitFor(() => expect(screen.getByText("settings.appearance").closest<HTMLElement>(".ant-card")!.style.display).toBe("none"));
    expect(screen.getByText("settings.urgentSound").closest<HTMLElement>(".ant-form-item")!.style.display).toBe("");
    expect(screen.getByText("settings.callSounds").closest<HTMLElement>(".ant-form-item")!.style.display).toBe("none");
    fireEvent.change(box, { target: { value: "zzzz" } });
    expect(await screen.findByText("settings.searchNone")).toBeTruthy();
  });

  it("shows the meeting chat notification choices with their defaults (T-565)", async () => {
    useSession.getState().setMe({ userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings });
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(screen.getByText("settings.meetingChatAccepted")).toBeTruthy();
    expect(screen.getByText("settings.meetingChatTentative")).toBeTruthy();
    expect(screen.getByText("settings.meetingChat_on")).toBeTruthy();
    expect(screen.getByText("settings.meetingChat_muteUntilJoin")).toBeTruthy();
    // T-567: each kind of calendar notification, banner and feed by default.
    expect(screen.getAllByText("settings.calendarShow_both")).toHaveLength(10); // T-567 calendar (4) and T-576/T-577 chats and channels (6)
    // T-574: a sound per kind, each one can be heard.
    expect(screen.getAllByText("settings.chime_chime")).toHaveLength(4);
    expect(screen.getAllByRole("button", { name: "settings.playSound" })).toHaveLength(4);
    // T-573: a sample banner.
    fireEvent.click(screen.getByRole("button", { name: "settings.testNotification" }));
    expect(await screen.findByText("settings.testNotificationText")).toBeTruthy();
    // T-571: urgent sounds and call sounds, on by default.
    expect(screen.getByRole("switch", { name: "settings.urgentSound" }).getAttribute("aria-checked")).toBe("true");
    expect(screen.getByRole("switch", { name: "settings.callSounds" }).getAttribute("aria-checked")).toBe("true");
    // T-566: the meeting start toggle, on by default.
    expect(screen.getByRole("switch", { name: "settings.meetingStartNotifications" }).getAttribute("aria-checked")).toBe("true");
    // T-706: Meet now start notifications, on by default.
    expect(screen.getByRole("switch", { name: "settings.meetNowStartNotifications" }).getAttribute("aria-checked")).toBe("true");
    // T-687: the meeting join bar, on by default, kept on this device and announced to the shell.
    const joinBar = screen.getByRole("switch", { name: "settings.meetingJoinBar" });
    expect(joinBar.getAttribute("aria-checked")).toBe("true");
    const told = vi.fn();
    window.addEventListener("bc-join-bar", told);
    fireEvent.click(joinBar);
    expect(localStorage.getItem("bc.meetingJoinBar")).toBe("off");
    expect(told).toHaveBeenCalled();
    fireEvent.click(joinBar);
    expect(localStorage.getItem("bc.meetingJoinBar")).toBeNull();
    window.removeEventListener("bc-join-bar", told);
  });

  it("turns the names under the app bar's icons off and on (T-365)", async () => {
    const save = vi.fn((next: typeof defaultSettings) => Promise.resolve(next));
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    const labels = screen.getByRole("switch", { name: "settings.appBarLabels" });
    expect(labels.getAttribute("aria-checked")).toBe("true");
    fireEvent.click(labels);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![0].appBarLabels).toBe(false);
    expect(useSession.getState().settings.appBarLabels).toBe(false);
  });

  it("saves a change made during a save after it, and takes back only a refused one (BUG-221)", async () => {
    const answers: { ok: () => void; no: () => void }[] = [];
    const save = vi.fn((next: typeof defaultSettings) => new Promise<typeof defaultSettings>((resolve, fail) =>
      answers.push({ ok: () => resolve(next), no: () => fail(new Error("offline")) })));
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    fireEvent.click(screen.getByRole("radio", { name: "settings.themeDark" }));
    fireEvent.click(screen.getByRole("radio", { name: "settings.densityCompact" }));
    expect(useSession.getState().settings).toMatchObject({ theme: "dark", density: "compact" });
    expect(save).toHaveBeenCalledTimes(1);
    answers[0]!.no();
    await waitFor(() => expect(save).toHaveBeenCalledTimes(2));
    expect(save.mock.calls[1]![0]).toMatchObject({ theme: "light", density: "compact" });
    answers[1]!.ok();
    await screen.findByText("settings.saved");
    expect(useSession.getState().settings).toMatchObject({ theme: "light", density: "compact" });
  });

  it("opens at the notification settings when asked by /notifications (T-114)", async () => {
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    window.history.replaceState(null, "", "/settings#notifications");
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    await waitFor(() => expect(scroll).toHaveBeenCalled());
    expect((scroll.mock.contexts[0] as HTMLElement).id).toBe("notifications");
    window.history.replaceState(null, "", "/");
  });

  it("opens one part of the settings at a time, a search looks in all, and the address can name a part (T-956)", async () => {
    const parts = () => [...document.querySelectorAll<HTMLElement>("[data-section]:not(.is-closed)")].map((part) => part.dataset.section);
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    expect(parts()).toEqual(["general"]);
    fireEvent.click(screen.getByRole("button", { name: "settings.section_privacy" }));
    expect(parts()).toEqual(["privacy"]);
    expect(screen.getByRole("button", { name: "settings.section_privacy" }).getAttribute("aria-current")).toBe("true");
    const box = screen.getByRole("searchbox", { name: "settings.search" });
    fireEvent.change(box, { target: { value: "theme" } });
    expect(parts()).toHaveLength(7);
    fireEvent.click(screen.getByRole("button", { name: "settings.section_calls" }));
    expect((box as HTMLInputElement).value).toBe("");
    expect(parts()).toEqual(["calls"]);
    // Asked from elsewhere while open: the part the named setting is in.
    window.history.replaceState(null, "", "/settings#bc-receipts");
    fireEvent(window, new Event("bc:settings-open"));
    expect(parts()).toEqual(["privacy"]);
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

  it("offers the voicemail switch when the calling policy lets the person choose, and how long calls ring (T-760, T-762)", async () => {
    const client = new QueryClient();
    const me = { userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [], settings: defaultSettings };
    useSession.getState().setMe(me);
    const save = vi.fn((next: typeof defaultSettings) => Promise.resolve(next));
    const { unmount } = render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    expect(screen.queryByRole("switch", { name: "settings.voicemail" })).toBeNull();
    expect(screen.getByLabelText("settings.ringSeconds")).toBeTruthy();
    unmount();
    useSession.getState().setMe({ ...me, chooseVoicemail: true });
    render(<QueryClientProvider client={client}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    const voicemail = screen.getByRole("switch", { name: "settings.voicemail" });
    expect(voicemail.getAttribute("aria-checked")).toBe("true");
    fireEvent.click(voicemail);
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1));
    expect(save.mock.calls[0]![0].voicemail).toBe(false);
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

  it("lists the apps that notified the person and turns one's notifications off (T-090)", async () => {
    vi.spyOn(api, "notifyingApps").mockResolvedValue([{ botId: "b1", name: "HelpBot", muted: false }, { botId: "b2", name: "Pager", muted: true }]);
    const save = vi.fn((next: typeof defaultSettings) => Promise.resolve(next));
    useSession.getState().setSettings({ ...defaultSettings, mutedApps: ["b2"] });
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={save} /></App></QueryClientProvider>);
    const help = await screen.findByRole("switch", { name: "HelpBot" });
    expect(help.getAttribute("aria-checked")).toBe("true");
    expect(screen.getByRole("switch", { name: "Pager" }).getAttribute("aria-checked")).toBe("false");
    fireEvent.click(help);
    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(save.mock.calls.at(-1)![0].mutedApps).toEqual(["b2", "b1"]);
    // T-575: an app on shows where it may notify: Banner and Activity, or only Activity.
    useSession.getState().setSettings({ ...defaultSettings, mutedApps: ["b2"] });
    expect(await screen.findAllByText("settings.calendarShow_both")).toBeTruthy();
  });

  it("chooses where channels open, on this device (T-1046)", () => {
    render(<QueryClientProvider client={new QueryClient()}><App><SettingsPage saveSettings={vi.fn()} /></App></QueryClientProvider>);
    const group = screen.getByRole("radiogroup", { name: "settings.channelOpening" });
    const choose = (option: string) => fireEvent.click(group.querySelector(`input[value="${option}"]`)!);
    choose("lastRead");
    expect(localStorage.getItem("bc.channelOpening")).toBe("lastRead");
    choose("auto");
    expect(localStorage.getItem("bc.channelOpening")).toBeNull();
  });
});
