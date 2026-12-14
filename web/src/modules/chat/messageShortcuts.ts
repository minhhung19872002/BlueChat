/** Single-character shortcuts on a selected message (T-536): BlueChat's defaults, which each person may change in Settings. */
export const MESSAGE_SHORTCUT_ACTIONS = ["reply", "edit", "delete", "save", "forward"] as const;

export type MessageShortcutAction = (typeof MESSAGE_SHORTCUT_ACTIONS)[number];

export const DEFAULT_MESSAGE_SHORTCUTS: Record<MessageShortcutAction, string> = { reply: "r", edit: "e", delete: "Delete", save: "s", forward: "f" };

/** The keys in effect: mine over the defaults ("" is off). */
export function effectiveShortcuts(mine: Record<string, string> | undefined): Record<MessageShortcutAction, string> {
  const keys = { ...DEFAULT_MESSAGE_SHORTCUTS };
  for (const action of MESSAGE_SHORTCUT_ACTIONS) if (mine && action in mine) keys[action] = mine[action]!;
  return keys;
}

/** The key a key press means here: one character in lower case, or Delete; anything else is not a shortcut key. */
export function shortcutKey(key: string): string | null {
  if (key === "Delete") return key;
  return key.length === 1 && key.trim() !== "" ? key.toLowerCase() : null;
}
