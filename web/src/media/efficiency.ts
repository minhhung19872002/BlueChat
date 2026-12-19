/**
 * Efficiency mode (T-748; Microsoft Support "Change settings in Microsoft Teams", read 2026-12-20, Settings › General › Efficiency mode):
 * "Use only when resources are low (Default)", "Never use efficiency mode", "Always use efficiency mode" — "Reduce processor and memory
 * usage"; "turning this setting on may affect some functionality such as camera resolution". Kept on this device. When on, the camera goes
 * out at 360p and 15 frames a second, and the app drops its animations and transitions.
 */
export const EFFICIENCY_KEY = "bc.efficiencyMode";
export type EfficiencyMode = "auto" | "never" | "always";

export function efficiencyMode(): EfficiencyMode {
  const value = localStorage.getItem(EFFICIENCY_KEY);
  return value === "never" || value === "always" ? value : "auto";
}

/** Few processor cores or little memory: what "reduced resources are detected" means here. */
export function lowResources(nav: Pick<Navigator, "hardwareConcurrency"> & { deviceMemory?: number } = navigator as Navigator & { deviceMemory?: number }): boolean {
  return (nav.hardwareConcurrency > 0 && nav.hardwareConcurrency <= 2) || (typeof nav.deviceMemory === "number" && nav.deviceMemory <= 2);
}

export function efficiencyOn(mode: EfficiencyMode = efficiencyMode(), low: boolean = lowResources()): boolean {
  return mode === "always" || (mode === "auto" && low);
}

/** Marks the page so the stylesheet drops animations; called at start and when the setting changes. */
export function applyEfficiency(): void {
  if (efficiencyOn()) document.documentElement.dataset.efficiency = "on";
  else delete document.documentElement.dataset.efficiency;
}

export function setEfficiencyMode(mode: EfficiencyMode): void {
  if (mode === "auto") localStorage.removeItem(EFFICIENCY_KEY); else localStorage.setItem(EFFICIENCY_KEY, mode);
  applyEfficiency();
}
