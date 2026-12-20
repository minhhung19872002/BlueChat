import { useState, type MouseEvent } from "react";

/**
 * The app bar's auto collapse (T-775; Microsoft Support "Change settings in Microsoft Teams": "Turn the Auto collapse app bar toggle on or
 * off to automatically collapse the app bar after you select an app"): selecting an app folds the bar to its icons; pointing at the bar
 * opens it again.
 */
export function useAutoCollapse(enabled: boolean) {
  const [collapsed, setCollapsed] = useState(false);
  return {
    collapsed: enabled && collapsed,
    onClick: enabled ? (event: MouseEvent<HTMLElement>) => { if ((event.target as HTMLElement).closest("a")) setCollapsed(true); } : undefined,
    onMouseEnter: enabled ? () => setCollapsed(false) : undefined,
  };
}
