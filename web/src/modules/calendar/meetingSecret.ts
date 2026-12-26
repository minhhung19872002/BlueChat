import { useEffect, useState } from "react";
import { useLocation, useNavigate } from "react-router-dom";

/**
 * The secret in a meeting's shared link (T-1000, docs/00 D154): `/meet/<ID>#k=<secret>`. A browser sends the fragment to no server and in no
 * Referer; here it is taken out of the address bar as the page opens and kept for this tab only, so that signing in or a reload does not lose
 * it. The API gets it in a request body.
 */
const storageKey = (code: string) => `bc.meet.${code}`;
const digits = (code: string) => code.replace(/\D/g, "");
const secretIn = (hash: string) => /^#k=([A-Za-z0-9]{20,64})$/.exec(hash)?.[1] ?? null;

/** Also in memory, for a browser that lets the page store nothing. */
const inMemory = new Map<string, string>();

function keep(code: string, secret: string) {
  inMemory.set(digits(code), secret);
  try { sessionStorage.setItem(storageKey(digits(code)), secret); } catch { /* in memory only */ }
}
function kept(code: string): string | null {
  try { return sessionStorage.getItem(storageKey(digits(code))) ?? inMemory.get(digits(code)) ?? null; } catch { return inMemory.get(digits(code)) ?? null; }
}
export function forgetMeetingSecret(code: string) {
  inMemory.delete(digits(code));
  try { sessionStorage.removeItem(storageKey(digits(code))); } catch { /* nothing kept */ }
}

/** Before anything is drawn, sent or logged: the secret leaves the address bar and the history entry. */
export function takeMeetingSecret() {
  const code = /^\/meet\/([^/]+)\/?$/.exec(window.location.pathname)?.[1];
  if (!code || !window.location.hash) return;
  const secret = secretIn(window.location.hash);
  if (secret) keep(code, secret);
  window.history.replaceState(window.history.state, "", window.location.pathname + window.location.search);
}

/** The secret this tab opened the meeting with, and how to forget it once it no longer works. A link opened inside the app is taken the same way. */
export function useMeetingSecret(code: string): [string | null, () => void] {
  const { hash, pathname, search } = useLocation();
  const navigate = useNavigate();
  const [forgotten, setForgotten] = useState<string | null>(null);
  const fresh = secretIn(hash);
  useEffect(() => {
    if (!hash) return;
    if (fresh) keep(code, fresh);
    navigate(pathname + search, { replace: true });
  }, [code, fresh, hash, navigate, pathname, search]);
  const secret = fresh ?? kept(code);
  return [secret === forgotten ? null : secret, () => { forgetMeetingSecret(code); setForgotten(secret); }];
}
