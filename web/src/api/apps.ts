import { request } from "./client";

/** An app of the organisation as its tabs need it (T-213, D87): its page and the hosts it may run on. */
export interface AppTabInfo { id: string; name: string; contentUrl: string; validDomains: string[] }
export interface TenantApp { id: string; name: string; description: string | null; blueIdClientId: string; contentUrl: string; validDomains: string[];
  enabled: boolean; tabs: number }
export interface AppTabToken { accessToken: string; expiresAt: string }
/** A custom app sent for the organisation's approval (T-214): new (appId null) or an update of a published app. */
export interface AppSubmission { id: string; appId: string | null; name: string; description: string | null; blueIdClientId: string;
  contentUrl: string; validDomains: string[]; status: "Pending" | "Published" | "Rejected"; submittedBy: string; submitterName: string;
  submittedAt: string; decidedAt: string | null; reason: string | null }
export interface AppSubmissionInput { appId: string | null; name: string; description: string | null; blueIdClientId: string; contentUrl: string;
  validDomains: string[] }
export interface AppInput { name: string; description: string | null; blueIdClientId: string; contentUrl: string; validDomains: string[]; enabled: boolean }

export const appsApi = {
  available: () => request<AppTabInfo[]>("GET", "/api/v1/apps"),
  token: (appId: string) => request<AppTabToken>("POST", `/api/v1/apps/${appId}/token`),
  list: () => request<TenantApp[]>("GET", "/api/v1/admin/apps"),
  create: (app: AppInput) => request<TenantApp>("POST", "/api/v1/admin/apps", app),
  update: (id: string, app: AppInput) => request<TenantApp>("PUT", `/api/v1/admin/apps/${id}`, app),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/admin/apps/${id}`),
  mySubmissions: () => request<AppSubmission[]>("GET", "/api/v1/apps/submissions"),
  submit: (app: AppSubmissionInput) => request<AppSubmission>("POST", "/api/v1/apps/submissions", app),
  pending: () => request<AppSubmission[]>("GET", "/api/v1/admin/apps/submissions"),
  publish: (id: string) => request<AppSubmission>("POST", `/api/v1/admin/apps/submissions/${id}/publish`),
  reject: (id: string, reason: string | null) => request<AppSubmission>("POST", `/api/v1/admin/apps/submissions/${id}/reject`, { reason }),
};

/**
 * Whether a page at <host> may talk to BlueChat as the app's tab: the content's own host, an exact valid domain, or "*." standing for
 * exactly one label (as the server's AppRules).
 */
export function appAllows(host: string, contentUrl: string, validDomains: string[]): boolean {
  const lower = host.toLowerCase();
  let content = "";
  try { content = new URL(contentUrl).host.toLowerCase(); } catch { /* not a URL: only the domains count */ }
  if (lower === content) return true;
  return validDomains.some((domain) => {
    if (!domain.startsWith("*.")) return lower === domain;
    const suffix = domain.slice(1);
    if (!lower.endsWith(suffix) || lower.length <= suffix.length) return false;
    return !lower.slice(0, lower.length - suffix.length).includes(".");
  });
}
