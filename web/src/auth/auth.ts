// Sign-in through BlueChat's server (BFF, docs/00 D32): the API signs in at BlueID and keeps the tokens; the browser only
// has the HttpOnly session cookie, sent automatically to the same origin. No token ever reaches page code.

/** Header the API requires on every cookie request that changes something (cross-site request forgery guard). */
export const CSRF_HEADER = "X-BlueChat-Csrf";

/** Headers for API and Gateway calls made with the session cookie. */
export function sessionHeaders(): Record<string, string> {
  return { [CSRF_HEADER]: "1" };
}

/** Whether to stay signed in after the browser closes (T-519): chosen on the sign-in page, remembered by this browser. */
const STAY_KEY = "bc.staySignedIn";
export function staysSignedIn(): boolean {
  try { return localStorage.getItem(STAY_KEY) === "1"; } catch { return false; }
}
export function setStaysSignedIn(stay: boolean): void {
  try { if (stay) localStorage.setItem(STAY_KEY, "1"); else localStorage.removeItem(STAY_KEY); } catch { /* storage off: asked again next time */ }
}

/** Goes to BlueID through the API; comes back to the current page. `claims` repeats an insufficient_claims demand (7.6). */
export function signIn(uiLocale?: string, claims?: string): Promise<void> {
  const query = new URLSearchParams({ returnTo: safeReturnPath(window.location.pathname + window.location.search) });
  if (uiLocale) query.set("lang", uiLocale);
  if (claims) query.set("claims", claims);
  if (staysSignedIn()) query.set("stay", "1");
  window.location.assign(`/auth/signin?${query.toString()}`);
  return Promise.resolve();
}

/** The claims of a `WWW-Authenticate: Bearer error="insufficient_claims", claims="…"` answer (contract 7.6), if any. */
export function insufficientClaims(header: string | null): string | null {
  if (!header || !/error="insufficient_claims"/.test(header)) return null;
  const match = /claims="([A-Za-z0-9_-]+)"/.exec(header);
  return match?.[1] ?? null;
}

export function safeReturnPath(path: string | undefined): string {
  return path && path.startsWith("/") && !path.startsWith("//") && !path.startsWith("/auth/") && !/[\\\u0000-\u001f\u007f]/.test(path)
    ? path
    : "/";
}

/** Signs out at BlueChat and at BlueID: a top-level form POST, so the browser follows BlueID's end-session redirect. */
export function signOut(): Promise<void> {
  const form = document.createElement("form");
  form.method = "POST";
  form.action = "/auth/signout";
  form.style.display = "none";
  document.body.appendChild(form);
  form.submit();
  return Promise.resolve();
}
