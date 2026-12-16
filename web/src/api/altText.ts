/** Alt text given to an image while composing (T-707): kept with the file until it is uploaded, then sent to the server. */
const altTexts = new WeakMap<File, string>();

/** "Enter alt text up to 240 characters" (Microsoft Support "Send a file, picture, or link in Microsoft Teams", read 2026-12-16). */
export const MAX_ALT_TEXT = 240;

export function setAltText(file: File, text: string): void {
  if (text.trim()) altTexts.set(file, text.trim().slice(0, MAX_ALT_TEXT)); else altTexts.delete(file);
}

export function altTextOf(file: File): string { return altTexts.get(file) ?? ""; }
