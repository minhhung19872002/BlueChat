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

/** Ctrl+Shift+digit opens that rail app; Ctrl+digit and Alt+digit stay with the browser (tab switching). */
export function appForShortcut(e: Pick<KeyboardEvent, "ctrlKey" | "metaKey" | "shiftKey" | "altKey" | "code">): RailApp | null {
  if (!(e.ctrlKey || e.metaKey) || !e.shiftKey || e.altKey) return null;
  const m = /^Digit([1-9])$/.exec(e.code);
  return m ? (railApps[Number(m[1]) - 1] ?? null) : null;
}
