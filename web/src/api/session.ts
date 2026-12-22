// The web session kept by the API (BFF, docs/00 D32). Separate from client.ts so the start-up path stays small.

/** The API would not say who is signed in; `title` is its reason, in the browser's language, when it gives one. */
export class SessionRefused extends Error {
  constructor(status: number, readonly title: string) { super(`auth/session: HTTP ${status}`); }
}

/** Whether the server has a session for this browser. */
export async function currentUser(): Promise<boolean> {
  const res = await fetch("/auth/session", { headers: { Accept: "application/json" }, cache: "no-store" });
  if (!res.ok) {
    // Refused for a reason of their own (locked, organisation suspended): the page says it (BUG-158).
    const reason = res.status === 403 ? await res.json().then((body: { title?: unknown }) => body.title, () => undefined) : undefined;
    throw new SessionRefused(res.status, typeof reason === "string" ? reason : "");
  }
  return ((await res.json()) as { signedIn: boolean }).signedIn;
}
