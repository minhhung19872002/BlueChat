import { UserManager, WebStorageStateStore, type User } from "oidc-client-ts";
import { config } from "../config";

// Sign-in through BlueID: authorization code + PKCE (S256) with oidc-client-ts, as in the other Blue products.
// Tokens live in sessionStorage (closing the browser signs out; never in a cookie readable by page content).
// The API and the Gateway receive the access token as a bearer token.
let manager: UserManager | null = null;

export const scopes = "openid profile email offline_access bluechat-api";

function userManager(): UserManager {
  if (!manager) {
    const origin = window.location.origin;
    const c = config();
    manager = new UserManager({
      authority: c.blueIdAuthority,
      client_id: c.clientId,
      redirect_uri: `${origin}/auth/callback`,
      post_logout_redirect_uri: `${origin}/`,
      response_type: "code",
      scope: scopes,
      // Refresh with the refresh token shortly before the access token expires.
      automaticSilentRenew: true,
      accessTokenExpiringNotificationTimeInSeconds: 60,
      userStore: new WebStorageStateStore({ store: window.sessionStorage }),
    });
  }
  return manager;
}

export async function currentUser(): Promise<User | null> {
  const user = await userManager().getUser();
  return user && !user.expired ? user : null;
}

/** A valid access token, renewing it with the refresh token when it has expired. */
export async function accessToken(): Promise<string | null> {
  const user = await userManager().getUser();
  if (!user) return null;
  if (user.expired) {
    try {
      const renewed = await userManager().signinSilent();
      return renewed?.access_token ?? null;
    } catch {
      return null;
    }
  }
  return user.access_token;
}

export function signIn(uiLocale?: string): Promise<void> {
  const returnTo = window.location.pathname + window.location.search;
  return userManager().signinRedirect({
    state: { returnTo },
    extraQueryParams: uiLocale ? { ui_locales: uiLocale } : undefined,
  });
}

/** Finishes the redirect from BlueID; returns where the user was going (same-origin paths only). */
export async function completeSignIn(): Promise<string> {
  const user = await userManager().signinRedirectCallback();
  return safeReturnPath((user.state as { returnTo?: string } | undefined)?.returnTo);
}

export function safeReturnPath(path: string | undefined): string {
  return path && path.startsWith("/") && !path.startsWith("//") && !path.startsWith("/auth/") && !/[\\\u0000-\u001f\u007f]/.test(path)
    ? path
    : "/";
}

export function signOut(): Promise<void> {
  return userManager().signoutRedirect();
}

export async function dropLocalSession(): Promise<void> {
  await userManager().removeUser();
}
