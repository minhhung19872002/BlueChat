import { useEffect, useState, type ReactNode } from "react";
import { initials, toneOf } from "../initials";

// People's photos from the organisation's directory (T-968). Whoever is on screen is asked about together; the answer is good for ten
// minutes, and a picture is read once per version. The API is loaded only then: the views that show people take their data from outside.

type PhotoSize = 48 | 96 | 240;
const ASK_AGAIN_MS = 10 * 60_000;
const GATHER_MS = 50;
const AFTER_FAILURE_MS = 30_000;
const MOST_AT_ONCE = 100;
const PERSON_ID = /^([0-9a-f]{8})-?([0-9a-f]{4})-?([0-9a-f]{4})-?([0-9a-f]{4})-?([0-9a-f]{12})$/i;

/** A person's id as the API writes it; a call names people by the same id without dashes. Anyone else has none. */
function personId(id: string | null | undefined): string | null {
  const parts = id ? PERSON_ID.exec(id) : null;
  return parts ? parts.slice(1).join("-").toLowerCase() : null;
}

const known = new Map<string, { version: string | null; at: number }>();
const pictures = new Map<string, Promise<string>>();
const listeners = new Set<() => void>();
const wanted = new Set<string>();
let gathering: number | undefined;

function want(userId: string) {
  const entry = known.get(userId);
  if (entry && Date.now() - entry.at < ASK_AGAIN_MS) return;
  wanted.add(userId);
  gathering ??= window.setTimeout(() => void ask(), GATHER_MS);
}

async function ask() {
  gathering = undefined;
  const ids = [...wanted];
  wanted.clear();
  for (let from = 0; from < ids.length; from += MOST_AT_ONCE) {
    const some = ids.slice(from, from + MOST_AT_ONCE);
    // Initials stay while the photos cannot be read; they are asked for again a little later if anyone is still on screen.
    try {
      const { api } = await import("../api/client");
      const found = new Map((await api.personPhotos(some)).map((photo) => [photo.userId, photo.version]));
      for (const id of some) known.set(id, { version: found.get(id) ?? null, at: Date.now() });
      listeners.forEach((listener) => listener());
    } catch {
      window.setTimeout(() => { if (listeners.size > 0) some.forEach(want); }, AFTER_FAILURE_MS);
    }
  }
}

export function usePersonPhoto(userId: string | null | undefined, size: PhotoSize): string | null {
  const id = personId(userId);
  const [version, setVersion] = useState<string | null>(() => (id ? known.get(id)?.version : null) ?? null);
  const [picture, setPicture] = useState<{ key: string; url: string } | null>(null);
  useEffect(() => {
    if (!id) { setVersion(null); return; }
    const look = () => setVersion(known.get(id)?.version ?? null);
    listeners.add(look);
    look();
    want(id);
    return () => { listeners.delete(look); };
  }, [id]);
  const key = id && version ? `${id}:${size}:${version}` : null;
  useEffect(() => {
    if (!key || !id || !version) return;
    let live = true;
    let loading = pictures.get(key);
    if (!loading) {
      loading = import("../api/tus").then(({ personPhotoUrl }) => personPhotoUrl(id, version, size));
      pictures.set(key, loading);
      loading.catch(() => pictures.delete(key));
    }
    loading.then((url) => { if (live) setPicture({ key, url }); }, () => undefined);
    return () => { live = false; };
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps
  return picture && picture.key === key ? picture.url : null;
}

/** The person's photo, filling the circle it is put in; without one, what is inside (their initials). */
export function PersonPhoto({ userId, size = 96, children }: { userId: string | null | undefined; size?: PhotoSize; children: ReactNode }) {
  const url = usePersonPhoto(userId, size);
  return url ? <img className="bc-person-photo" src={url} alt="" /> : <>{children}</>;
}

/** The small round picture before a name (T-969), in messages and lists of people: the photo, or initials in the person's own tone. */
export function PersonFace({ userId, name }: { userId: string | null | undefined; name: string }) {
  return <span className="bc-person-face" data-tone={toneOf(userId || name)} aria-hidden="true"><PersonPhoto userId={userId} size={48}>{initials(name)}</PersonPhoto></span>;
}
