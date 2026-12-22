import { useQuery } from "@tanstack/react-query";
import { inDesktopApp } from "../desktop/bridge";

/** The Windows app this server offers (docs/00 D69): the part of its signed manifest a download needs. */
export interface DesktopRelease { version: string; url: string; size: number }

/** The release at /desktop/windows-x64.json; null when none is published. The download must be on this server. */
export async function fetchDesktopRelease(): Promise<DesktopRelease | null> {
  try {
    const response = await fetch("/desktop/windows-x64.json");
    if (!response.ok) return null;
    // The installer when the release has one (T-904), else the zipped app.
    const { version, url: zip, setup, size } = await response.json() as Partial<DesktopRelease> & { setup?: string };
    const url = setup ?? zip;
    if (typeof version !== "string" || typeof url !== "string" || typeof size !== "number") return null;
    return new URL(url).origin === window.location.origin ? { version, url, size } : null;
  } catch {
    return null; // nothing published: some servers answer with the web app's own page
  }
}

/** The Windows app to offer: only in a browser on Windows (T-901). */
export function useDesktopRelease(): DesktopRelease | null {
  const wanted = !inDesktopApp() && navigator.userAgent.includes("Windows NT");
  return useQuery({ queryKey: ["desktop-release"], queryFn: fetchDesktopRelease, enabled: wanted, staleTime: 3_600_000 }).data ?? null;
}
