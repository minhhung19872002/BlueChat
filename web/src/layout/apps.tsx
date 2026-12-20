import {
  AppstoreOutlined,
  BellOutlined,
  CalendarOutlined,
  CarryOutOutlined,
  FolderOutlined,
  MessageOutlined,
  PhoneOutlined,
  TeamOutlined,
} from "@ant-design/icons";
import type { ReactNode } from "react";

// The app rail (spec §7.1): activity, chat, teams, calendar, calls, files, apps. Order = keyboard shortcut number.
export type AppKey = "activity" | "chat" | "teams" | "calendar" | "calls" | "files" | "apps" | "events";

export interface RailApp {
  key: AppKey;
  path: string;
  icon: ReactNode;
}

export const railApps: RailApp[] = [
  { key: "activity", path: "/activity", icon: <BellOutlined /> },
  { key: "chat", path: "/chat", icon: <MessageOutlined /> },
  { key: "teams", path: "/teams", icon: <TeamOutlined /> },
  { key: "calendar", path: "/calendar", icon: <CalendarOutlined /> },
  { key: "calls", path: "/calls", icon: <PhoneOutlined /> },
  { key: "files", path: "/files", icon: <FolderOutlined /> },
  { key: "apps", path: "/apps", icon: <AppstoreOutlined /> },
  // Events (T-834): webinars and town halls in one place; under "More apps" until pinned, as an app added to the bar.
  { key: "events", path: "/events", icon: <CarryOutOutlined /> },
];

/** Pinned when no admin set the bar up: every app but Events. */
export const DEFAULT_PINNED: AppKey[] = ["activity", "chat", "teams", "calendar", "calls", "files", "apps"];

/** The app bar (T-237): the admin's pins in their order, less those I unpinned, then my own pins; the rest are under "More apps". */
export function appBar(setup: { pinnedApps: string[]; userPinning: boolean } | undefined, mine: { pinnedApps?: string[]; unpinnedApps?: string[] }) {
  const admin = setup?.pinnedApps ?? [...DEFAULT_PINNED];
  const userPinning = setup?.userPinning ?? true;
  let keys = admin;
  if (userPinning) {
    keys = admin.filter((k) => !(mine.unpinnedApps ?? []).includes(k));
    keys = [...keys, ...(mine.pinnedApps ?? []).filter((k) => !keys.includes(k))];
  }
  const pinned = keys.map((k) => railApps.find((a) => a.key === k)).filter((a): a is RailApp => a !== undefined);
  return { pinned, more: railApps.filter((a) => !keys.includes(a.key)), admin, userPinning };
}

/** Ctrl+Shift+digit opens that rail app; in a browser Ctrl+digit and Alt+digit stay with it (tab switching). The desktop app has no
 *  tabs, so there Ctrl+digit opens the app too (T-408; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14:
 *  "Open 1st app on app bar." Ctrl+1 … Ctrl+9). */
/** Apps on the phone's bottom bar before "More" (D137). */
export const PHONE_BAR_APPS = 4;

/** What the bar shows and what goes under "More": on a phone only four apps fit beside "More" (D137). */
export function barFor(pinned: RailApp[], more: RailApp[], narrow: boolean): { onBar: RailApp[]; more: RailApp[] } {
  // Five slots in all: five apps when nothing else is under More, else four and More.
  const slots = pinned.length + (more.length > 0 ? 1 : 0);
  const onBar = narrow && slots > PHONE_BAR_APPS + 1 ? pinned.slice(0, PHONE_BAR_APPS) : pinned;
  return { onBar, more: [...pinned.slice(onBar.length), ...more] };
}

export function appForShortcut(e: Pick<KeyboardEvent, "ctrlKey" | "metaKey" | "shiftKey" | "altKey" | "code">, desktop = false): RailApp | null {
  if (!(e.ctrlKey || e.metaKey) || e.altKey || (!e.shiftKey && !desktop)) return null;
  const m = /^Digit([1-9])$/.exec(e.code);
  return m ? (railApps[Number(m[1]) - 1] ?? null) : null;
}
