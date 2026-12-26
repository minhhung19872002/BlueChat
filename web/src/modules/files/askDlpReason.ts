import type { TFunction } from "i18next";

const SHOWN = 5;

/** Asks why files with protected information are shared all the same (BUG-343), as for a message (T-254): one question for all of them. */
export function askDlpReason(t: TFunction, names: string[]): string | null {
  const shown = names.slice(0, SHOWN).join(", ") + (names.length > SHOWN ? " …" : "");
  return window.prompt(t("files.dlpReason", { count: names.length, names: shown }));
}
