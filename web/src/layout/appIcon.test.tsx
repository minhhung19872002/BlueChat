import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const { counts, listeners } = vi.hoisted(() => ({ counts: { chats: 2, teams: 1 }, listeners: new Set<(event: { type: string }) => void>() }));
vi.mock("../api/activityBadge", () => ({ TEAMS_BADGE_REFRESH: "bc:teams-badge", unreadChatCount: async () => counts.chats, teamsBadgeCount: async () => counts.teams }));
vi.mock("../realtime/gateway", () => ({ onEvent: (listener: (event: { type: string }) => void) => { listeners.add(listener); return () => listeners.delete(listener); } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));

let standalone: boolean;
const setAppBadge = vi.fn(async () => undefined);
beforeEach(() => {
  vi.resetModules();
  localStorage.clear();
  standalone = true;
  setAppBadge.mockClear();
  vi.stubGlobal("matchMedia", (query: string) => ({ matches: query.includes("standalone") ? standalone : true, addEventListener: () => undefined, removeEventListener: () => undefined }));
  Object.assign(navigator, { setAppBadge });
});
afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

describe("the installed app's icon (T-996)", () => {
  it("counts unread chats and channels, and follows new messages; not in a browser tab", async () => {
    const { useAppIconBadge } = await import("./appIcon");
    function Icon() { useAppIconBadge(true); return null; }
    render(<Icon />);
    await waitFor(() => expect(setAppBadge).toHaveBeenLastCalledWith(3));
    counts.chats = 0;
    listeners.forEach((listener) => listener({ type: "chat.list.changed" }));
    await waitFor(() => expect(setAppBadge).toHaveBeenLastCalledWith(1));
    cleanup();
    setAppBadge.mockClear();
    standalone = false;
    render(<Icon />);
    await new Promise((resolve) => setTimeout(resolve, 700));
    expect(setAppBadge).not.toHaveBeenCalled();
  });
});

describe("the offer to install (T-996)", () => {
  const load = async () => {
    vi.resetModules();
    const icon = await import("./appIcon");
    const { InstallOffer } = await import("./InstallOffer");
    icon.watchInstall();
    render(<InstallOffer />);
    return icon;
  };
  const browserSays = (outcome = "accepted") => {
    const event = Object.assign(new Event("beforeinstallprompt", { cancelable: true }), { prompt: vi.fn(async () => undefined), userChoice: Promise.resolve({ outcome }) });
    act(() => { window.dispatchEvent(event); });
    return event;
  };

  it("shows only once the browser can install, and closing it is for good", async () => {
    await load();
    expect(screen.queryByText("install.offer")).toBeNull();
    expect(browserSays().defaultPrevented).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "install.dismiss" }));
    expect(screen.queryByText("install.offer")).toBeNull();
    cleanup();
    await load(); // opened again another day
    browserSays();
    expect(screen.queryByText("install.offer")).toBeNull();
  });

  it("asks the browser to install, and takes a no there as a no", async () => {
    await load();
    const event = browserSays("dismissed");
    fireEvent.click(screen.getByRole("button", { name: "install.install" }));
    await waitFor(() => expect(localStorage.getItem("bc.installOfferDismissed")).toBe("1"));
    expect(event.prompt).toHaveBeenCalledTimes(1);
    browserSays();
    expect(screen.queryByText("install.offer")).toBeNull();
  });
});
