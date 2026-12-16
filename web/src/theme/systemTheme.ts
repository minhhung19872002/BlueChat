import { useEffect, useState } from "react";
import type { ThemeChoice, ThemeName } from "../api/types";

/** The operating system's wishes, as the browser reports them. */
const QUERIES = ["(forced-colors: active)", "(prefers-contrast: more)", "(prefers-color-scheme: dark)"] as const;

const matches = (query: string) => typeof window !== "undefined" && typeof window.matchMedia === "function" && window.matchMedia(query).matches;

/**
 * "Follow operating system theme" (T-729; Microsoft Support "Customize the appearance in Microsoft Teams for personal use", read 2026-12-16:
 * "Follow operating system theme, Light, Dark, or High Contrast"): the system's high contrast first, then its dark mode, else light.
 */
export function resolveTheme(choice: ThemeChoice): ThemeName {
  if (choice !== "system") return choice;
  if (matches(QUERIES[0]) || matches(QUERIES[1])) return "contrast";
  return matches(QUERIES[2]) ? "dark" : "light";
}

/** The theme to draw with now; a "system" choice follows the operating system as it changes. */
export function useResolvedTheme(choice: ThemeChoice): ThemeName {
  const [theme, setTheme] = useState(() => resolveTheme(choice));
  useEffect(() => {
    setTheme(resolveTheme(choice));
    if (choice !== "system" || typeof window.matchMedia !== "function") return;
    const lists = QUERIES.map((query) => window.matchMedia(query));
    const update = () => setTheme(resolveTheme(choice));
    lists.forEach((list) => list.addEventListener?.("change", update));
    return () => lists.forEach((list) => list.removeEventListener?.("change", update));
  }, [choice]);
  return theme;
}
