import {
  AppstoreOutlined,
  BellOutlined,
  CalendarOutlined,
  FolderOutlined,
  MessageOutlined,
  PhoneOutlined,
  TeamOutlined,
} from "@ant-design/icons";
import type { ReactNode } from "react";

// The app rail (spec §7.1): activity, chat, teams, calendar, calls, files, apps. Order = keyboard shortcut number.
export type AppKey = "activity" | "chat" | "teams" | "calendar" | "calls" | "files" | "apps";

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
];

/** The app bar (T-237): the admin's pins in their order, less those I unpinned, then my own pins; the rest are under "More apps". */
export function appBar(setup: { pinnedApps: string[]; userPinning: boolean } | undefined, mine: { pinnedApps?: string[]; unpinnedApps?: string[] }) {
  const admin = setup?.pinnedApps ?? railApps.map((a) => a.key as string);
  const userPinning = setup?.userPinning ?? true;
  let keys = admin;
  if (userPinning) {
    keys = admin.filter((k) => !(mine.unpinnedApps ?? []).includes(k));
    keys = [...keys, ...(mine.pinnedApps ?? []).filter((k) => !keys.includes(k))];
  }
  const pinned = keys.map((k) => railApps.find((a) => a.key === k)).filter((a): a is RailApp => a !== undefined);
  return { pinned, more: railApps.filter((a) => !keys.includes(a.key)), admin, userPinning };
}

/** Ctrl+Shift+digit opens that rail app; Ctrl+digit and Alt+digit stay with the browser (tab switching). */
export function appForShortcut(e: Pick<KeyboardEvent, "ctrlKey" | "metaKey" | "shiftKey" | "altKey" | "code">): RailApp | null {
  if (!(e.ctrlKey || e.metaKey) || !e.shiftKey || e.altKey) return null;
  const m = /^Digit([1-9])$/.exec(e.code);
  return m ? (railApps[Number(m[1]) - 1] ?? null) : null;
}
