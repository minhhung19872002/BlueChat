import { theme, type ThemeConfig } from "antd";
import type { Density, FontScale, ThemeName } from "../api/types";

// The only place colours are defined (spec §7.1, lesson 11). Components read them through Ant Design tokens or the
// CSS custom properties written by applyCssVariables(); TSX files never contain colour literals. Every text/background
// pair below is checked for WCAG AA contrast by tokens.test.ts in all three themes.
// BlueChat's own identity: deep sea blue rail, sea-blue accent (not another product's colours).

export interface Palette {
  bg: string;
  surface: string;
  surfaceRaised: string;
  rail: string;
  onRail: string;
  railActive: string;
  onRailActive: string;
  text: string;
  textMuted: string;
  primary: string;
  onPrimary: string;
  border: string;
  selected: string;
  onSelected: string;
  danger: string;
  success: string;
  warning: string;
  focus: string;
}

export const palettes: Record<ThemeName, Palette> = {
  light: {
    bg: "#f4f7f9",
    surface: "#ffffff",
    surfaceRaised: "#e8eef2",
    rail: "#0e3b52",
    onRail: "#e6f1f6",
    railActive: "#1f6f96",
    onRailActive: "#ffffff",
    text: "#14212b",
    textMuted: "#4a5a66",
    primary: "#0b5c8a",
    onPrimary: "#ffffff",
    border: "#7b909e",
    selected: "#d6e8f2",
    onSelected: "#0a2f45",
    danger: "#b3261e",
    success: "#1b6e3c",
    warning: "#7d5200",
    focus: "#0b5c8a",
  },
  dark: {
    bg: "#0f171c",
    surface: "#172229",
    surfaceRaised: "#20303a",
    rail: "#0a1318",
    onRail: "#d7e6ee",
    railActive: "#1c3a4c",
    onRailActive: "#e6f1f6",
    text: "#e4edf2",
    textMuted: "#aebdc7",
    primary: "#7cc4ea",
    onPrimary: "#062a3d",
    border: "#6b808d",
    selected: "#1c4660",
    onSelected: "#e4f2fa",
    danger: "#f2b8b5",
    success: "#8fd6a4",
    warning: "#f0c674",
    focus: "#7cc4ea",
  },
  contrast: {
    bg: "#000000",
    surface: "#000000",
    surfaceRaised: "#101010",
    rail: "#000000",
    onRail: "#ffffff",
    railActive: "#ffff00",
    onRailActive: "#000000",
    text: "#ffffff",
    textMuted: "#e6e6e6",
    primary: "#ffff00",
    onPrimary: "#000000",
    border: "#ffffff",
    selected: "#1aebff",
    onSelected: "#000000",
    danger: "#ff8080",
    success: "#7dff9b",
    warning: "#ffd24d",
    focus: "#ffff00",
  },
};

/**
 * Text highlight colours for the composer (T-336). They are stored in the message, so they are the same in every theme; text on them is
 * always {@link onHighlight}, which tokens.test.ts checks reaches 7:1 on each (Microsoft Support "What's new in Microsoft Teams",
 * August-September 2026: "Improvements to text highlighting in dark and high-contrast modes help your content stand out more clearly").
 */
export const highlights = { yellow: "#fff176", green: "#b9f6ca", blue: "#b3e5fc", pink: "#f8bbd0" } as const;
export type HighlightName = keyof typeof highlights;
export const onHighlight = "#111111";

/**
 * Pens for marks on a shared screen (T-366): the shared picture is the same for everyone, whatever their theme, so the pens are too —
 * red, blue, green, amber and near-black, apart from each other on light and dark slides alike.
 */
export const pens = ["#e53935", "#1e88e5", "#43a047", "#ffb300", "#212121"] as const;

/** "r,g,b" of a hex or rgb()/rgba() colour (a sent message comes back from the server as rgba), so both forms compare. */
export function colourChannels(colour: string): string {
  const hex = /^#([0-9a-f]{6})$/i.exec(colour.trim());
  if (hex) return [0, 2, 4].map((at) => parseInt(hex[1]!.slice(at, at + 2), 16)).join(",");
  const rgb = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i.exec(colour.trim());
  return rgb ? [rgb[1], rgb[2], rgb[3]].join(",") : "";
}


/** Text-on-background pairs that must reach 4.5:1 (WCAG 1.4.3), and UI parts that must reach 3:1 (1.4.11). */
export const textPairs: [keyof Palette, keyof Palette][] = [
  ["text", "bg"],
  ["text", "surface"],
  ["text", "surfaceRaised"],
  ["textMuted", "surface"],
  ["textMuted", "bg"],
  ["textMuted", "surfaceRaised"],
  ["onRail", "rail"],
  ["onRailActive", "railActive"],
  ["onPrimary", "primary"],
  ["onSelected", "selected"],
  ["primary", "surface"],
  ["danger", "surface"],
  ["success", "surface"],
  ["success", "surfaceRaised"],
  ["warning", "surface"],
  ["warning", "surfaceRaised"],
  ["danger", "surfaceRaised"],
  ["primary", "surfaceRaised"],
];

export const uiPairs: [keyof Palette, keyof Palette][] = [
  ["border", "surface"],
  ["focus", "surface"],
  ["focus", "bg"],
];

export function antdTheme(name: ThemeName, density: Density): ThemeConfig {
  const p = palettes[name];
  const algorithms = [name === "light" ? theme.defaultAlgorithm : theme.darkAlgorithm];
  if (density === "compact") algorithms.push(theme.compactAlgorithm);
  return {
    algorithm: algorithms,
    token: {
      colorPrimary: p.primary,
      colorLink: p.primary,
      colorBgBase: p.surface,
      colorBgLayout: p.bg,
      colorBgContainer: p.surface,
      colorBgElevated: p.surfaceRaised,
      colorTextBase: p.text,
      // Ant Design derives secondary text with alpha; use the checked muted colour instead.
      colorTextSecondary: p.textMuted,
      colorTextDescription: p.textMuted,
      colorTextPlaceholder: p.textMuted,
      colorBorder: p.border,
      colorError: p.danger,
      colorPrimaryText: p.primary,
      borderRadius: 8,
      fontFamily: fontStack,
    },
    components: {
      Button: { primaryColor: p.onPrimary },
      Menu: { itemSelectedBg: p.selected, itemSelectedColor: p.onSelected },
    },
  };
}

/** System fonts per script so every language renders with native glyphs. */
export const fontStack =
  'system-ui, -apple-system, "Segoe UI", Roboto, "Noto Sans", "Noto Sans CJK SC", "Noto Sans CJK JP", "Noto Sans CJK KR", ' +
  '"Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans Thai", "Helvetica Neue", Arial, sans-serif';

/**
 * A palette as --bc-* variables for one part of the page (T-585: the call screen kept dark): set on that element, they win over the
 * page's own for everything inside it. Nothing when the page already uses a dark or high-contrast palette.
 */
export function scopedPalette(name: ThemeName, pageTheme: ThemeName): Record<string, string> | undefined {
  if (pageTheme !== "light" || name === "light") return undefined;
  const vars: Record<string, string> = Object.fromEntries(Object.entries(palettes[name]).map(([k, v]) => [`--bc-${k}`, v]));
  vars["colorScheme"] = "dark";
  return vars;
}

/** Writes the palette as --bc-* variables, the colour scheme and the root font size (text-size setting). */
export function applyAppearance(name: ThemeName, density: Density, fontScale: FontScale): void {
  const root = document.documentElement;
  for (const [k, v] of Object.entries(palettes[name])) root.style.setProperty(`--bc-${k}`, v);
  root.style.setProperty("color-scheme", name === "light" ? "light" : "dark");
  root.style.fontSize = `${fontScale * 100}%`;
  root.style.setProperty("--bc-onHighlight", onHighlight);
  root.dataset.theme = name;
  root.dataset.density = density;
}
