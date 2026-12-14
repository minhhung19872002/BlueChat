import { clientPlatform } from "./presence/PresenceHeartbeat";

/**
 * Diagnostic logs (T-461; Microsoft Support "Keyboard shortcuts for Microsoft Teams", read 2026-12-14: "Download diagnostic logs."
 * Ctrl+Alt+Shift+1): the last problems this tab saw — page errors, unhandled promise failures and API calls that failed — kept in
 * memory only, and saved as a file the person chooses to send. No message text: an API call keeps its method, path (without the query,
 * which may hold search words), status and error code.
 */
export interface DiagnosticEntry { at: string; kind: "error" | "rejection" | "api"; text: string }

const MAX_ENTRIES = 200;
const entries: DiagnosticEntry[] = [];
let started = false;

export function recordDiagnostic(kind: DiagnosticEntry["kind"], text: string) {
  entries.push({ at: new Date().toISOString(), kind, text: text.length > 500 ? `${text.slice(0, 499)}…` : text });
  if (entries.length > MAX_ENTRIES) entries.splice(0, entries.length - MAX_ENTRIES);
}

/** A failed API call: only where it went and how it failed. */
export function recordApiFailure(method: string, path: string, status: number, code: string) {
  recordDiagnostic("api", `${method} ${path.split("?")[0]} → ${status} ${code}`);
}

export function startDiagnostics() {
  if (started) return;
  started = true;
  window.addEventListener("error", (event) => recordDiagnostic("error", `${event.message} (${event.filename}:${event.lineno}:${event.colno})`));
  window.addEventListener("unhandledrejection", (event) => {
    const reason = event.reason as unknown;
    recordDiagnostic("rejection", reason instanceof Error ? `${reason.name}: ${reason.message}` : String(reason));
  });
}

export function diagnosticReport(now = new Date()) {
  return {
    createdAt: now.toISOString(),
    appVersion: __BC_VERSION__,
    platform: clientPlatform(),
    userAgent: navigator.userAgent,
    language: navigator.language,
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    online: navigator.onLine,
    screen: `${window.screen.width}x${window.screen.height}@${window.devicePixelRatio}`,
    window: `${window.innerWidth}x${window.innerHeight}`,
    entries: [...entries],
  };
}

/** Saves the report as a JSON file through the browser's download. */
export function downloadDiagnostics(now = new Date()) {
  const blob = new Blob([JSON.stringify(diagnosticReport(now), null, 2)], { type: "application/json" });
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = `bluechat-diagnostics-${now.toISOString().replace(/[:.]/g, "-")}.json`;
  document.body.appendChild(link);
  link.click();
  link.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 0);
}
