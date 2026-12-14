import { useEffect, useState } from "react";
import { callsApi, type SpeedDialEntry } from "../../api/calls";

/** People of the organisation matching what I type (two letters at least). */
export function usePeopleSearch(query: string): SpeedDialEntry[] {
  const [found, setFound] = useState<SpeedDialEntry[]>([]);
  useEffect(() => {
    if (query.trim().length < 2) { setFound([]); return; }
    let live = true;
    const timer = window.setTimeout(() => void callsApi.people(query.trim())
      .then((people) => { if (live) setFound(people.map((p) => ({ userId: p.userId, displayName: p.displayName }))); }).catch(() => undefined), 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query]);
  return found;
}
