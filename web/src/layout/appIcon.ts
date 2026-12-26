import { useEffect, useSyncExternalStore } from "react";
import { TEAMS_BADGE_REFRESH, teamsBadgeCount, unreadChatCount } from "../api/activityBadge";
import { isFollowedActivity } from "../api/types";
import { inDesktopApp } from "../desktop/bridge";
import { onEvent } from "../realtime/gateway";
import { isPopOutWindow } from "./popOut";

// BlueChat installed from the browser (T-996): the count on its icon, and the offer to install it.

/** Kept while the installed app has someone signed in: the service worker counts on the icon only then (public/sw.js). */
const INSTALLED = "bc-installed";

type BadgeNavigator = { setAppBadge?: (count?: number) => Promise<void>; clearAppBadge?: () => Promise<void> };
const badge = () => navigator as Navigator & BadgeNavigator;

export const isInstalled = () => (typeof window.matchMedia === "function" && window.matchMedia("(display-mode: standalone)").matches)
  || (navigator as Navigator & { standalone?: boolean }).standalone === true;

/** Unread chats and channels with unread mentions or followed replies: the numbers on Chat and Teams. Activity repeats those, so it is not added. */
export function useAppIconBadge(on: boolean): void {
  useEffect(() => {
    if (!on || !badge().setAppBadge || inDesktopApp() || isPopOutWindow() || !isInstalled()) return;
    if (typeof caches !== "undefined") void caches.open(INSTALLED).catch(() => undefined);
    let live = true;
    let timer: number | null = null;
    const load = () => {
      if (timer !== null) return;
      timer = window.setTimeout(() => {
        timer = null;
        void Promise.all([unreadChatCount(), teamsBadgeCount()])
          .then(([chats, teams]) => { if (live) return badge().setAppBadge!(chats + teams); }).catch(() => undefined);
      }, 600);
    };
    load();
    const off = onEvent((event) => {
      if (event.type === "chat.message.created" || event.type === "chat.list.changed" || event.type === "activity.new" || isFollowedActivity(event)) load();
    });
    // Coming back to the app too: what was read elsewhere meanwhile.
    const events: [EventTarget, string][] = [[window, TEAMS_BADGE_REFRESH], [window, "bc:connected"], [document, "visibilitychange"]];
    for (const [target, name] of events) target.addEventListener(name, load);
    return () => {
      live = false;
      off();
      for (const [target, name] of events) target.removeEventListener(name, load);
      if (timer !== null) window.clearTimeout(timer);
    };
  }, [on]);
}

/** Nobody is signed in: the icon counts nothing, now and from the next push. */
export async function clearAppIcon(): Promise<void> {
  await Promise.all([badge().clearAppBadge?.().catch(() => undefined), typeof caches !== "undefined" ? caches.delete(INSTALLED).catch(() => false) : undefined]);
}

interface InstallPrompt extends Event { prompt: () => Promise<unknown>; userChoice: Promise<{ outcome: "accepted" | "dismissed" }> }
const DISMISSED = "bc.installOfferDismissed";
let prompt: InstallPrompt | null = null;
let dismissed = false;
const listeners = new Set<() => void>();
const changed = () => listeners.forEach((listener) => listener());
const subscribe = (listener: () => void) => { listeners.add(listener); return () => { listeners.delete(listener); }; };

/** The browser says once, early, that BlueChat can be installed; kept for when the person asks. */
export function watchInstall(): void {
  window.addEventListener("beforeinstallprompt", (event) => {
    if (inDesktopApp() || isPopOutWindow()) return;
    event.preventDefault();
    prompt = event as InstallPrompt;
    changed();
  });
  window.addEventListener("appinstalled", () => { prompt = null; changed(); });
}

/** Whether BlueChat can be installed from here, now. */
export const useInstallable = (): boolean => useSyncExternalStore(subscribe, () => prompt !== null);

function offered(): boolean {
  if (prompt === null || dismissed) return false;
  try { return localStorage.getItem(DISMISSED) !== "1"; } catch { return true; }
}
/** Whether to offer it without being asked: never again once refused, here or in the browser's own dialog. */
export const useInstallOffer = (): boolean => useSyncExternalStore(subscribe, offered);

export function dismissInstallOffer(): void {
  dismissed = true;
  try { localStorage.setItem(DISMISSED, "1"); } catch { /* storage off: until the page is closed */ }
  changed();
}

export async function install(): Promise<void> {
  const asked = prompt;
  if (!asked) return;
  prompt = null; // a prompt works once; the browser sends another when it may be asked again
  changed();
  await asked.prompt();
  if ((await asked.userChoice).outcome === "dismissed") dismissInstallOffer();
}
