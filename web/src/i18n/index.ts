import i18n from "i18next";
import ICU from "i18next-icu";
import { initReactI18next } from "react-i18next";
import en from "./locales/en.json";
import vi from "./locales/vi.json";

// UI strings live only in locales/<lang>.json (ICU MessageFormat: plurals and named variables, never string
// concatenation). English is the source and fallback; a new language is a new file plus one line here (spec §0.2).
export const resources = { en: { translation: en }, vi: { translation: vi } } as const;
export const supportedLanguages = Object.keys(resources);
/** The language until the person chooses one in Settings: English for every Blue app (owner's decision 2026-12-14), not the browser's. */
export const DEFAULT_LANGUAGE = "en";

void i18n
  .use(ICU)
  .use(initReactI18next)
  .init({
    resources,
    lng: DEFAULT_LANGUAGE,
    fallbackLng: "en",
    interpolation: { escapeValue: false },
    returnNull: false,
  });

/** Best UI language for a list of BCP 47 tags: exact, then base language, then English. */
export function pickLanguage(tags: readonly string[]): string {
  for (const tag of tags) {
    if (supportedLanguages.includes(tag)) return tag;
    const base = tag.split("-")[0] ?? "";
    if (supportedLanguages.includes(base)) return base;
  }
  return "en";
}

/** Writing direction of a locale (for dir on <html> and Ant Design's direction). */
export function directionOf(locale: string): "ltr" | "rtl" {
  const base = locale.split("-")[0] ?? "";
  return ["ar", "he", "fa", "ur", "ps", "yi", "dv", "ku"].includes(base) ? "rtl" : "ltr";
}

/** Applies a UI language: i18next, <html lang> and <html dir>. */
export async function applyLanguage(preferred: string | null): Promise<string> {
  const lang = preferred && supportedLanguages.includes(preferred) ? preferred : DEFAULT_LANGUAGE;
  if (i18n.language !== lang) await i18n.changeLanguage(lang);
  document.documentElement.lang = lang;
  document.documentElement.dir = directionOf(lang);
  void import("../desktop/bridge").then((bridge) => bridge.languageHost(lang));
  return lang;
}

export default i18n;
