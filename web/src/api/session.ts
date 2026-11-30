// The web session kept by the API (BFF, docs/00 D32). Separate from client.ts so the start-up path stays small.

/** Whether the server has a session for this browser. */
export async function currentUser(): Promise<boolean> {
  const res = await fetch("/auth/session", { headers: { Accept: "application/json" }, cache: "no-store" });
  if (!res.ok) throw new Error(`auth/session: HTTP ${res.status}`);
  return ((await res.json()) as { signedIn: boolean }).signedIn;
}
