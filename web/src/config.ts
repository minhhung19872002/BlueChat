// Runtime configuration, served as /config.json by the web container so one build fits every install.
export interface RuntimeConfig {
  /** BlueID issuer URL. Empty when BlueID is not set up yet: sign-in is then unavailable (spec §2.1). The browser never
   * talks to BlueID itself: the API signs in (BFF, docs/00 D32). */
  blueIdAuthority: string;
  /** Base URL of the API: "" (same origin). The session cookie is host-only, so another origin cannot work. */
  apiUrl: string;
  /** Base URL of the Gateway: "" (same origin), for the same reason. */
  gatewayUrl: string;
}

let current: RuntimeConfig | null = null;

export async function loadConfig(): Promise<RuntimeConfig> {
  if (current) return current;
  const res = await fetch("/config.json", { cache: "no-store" });
  if (!res.ok) throw new Error(`config.json: HTTP ${res.status}`);
  const raw = (await res.json()) as Partial<RuntimeConfig>;
  current = {
    blueIdAuthority: (raw.blueIdAuthority ?? "").trim().replace(/\/+$/, ""),
    apiUrl: (raw.apiUrl ?? "").trim().replace(/\/+$/, ""),
    gatewayUrl: (raw.gatewayUrl ?? "").trim().replace(/\/+$/, ""),
  };
  return current;
}

export function config(): RuntimeConfig {
  if (!current) throw new Error("Configuration not loaded");
  return current;
}

export function isBlueIdConfigured(c: RuntimeConfig): boolean {
  return c.blueIdAuthority.length > 0;
}
