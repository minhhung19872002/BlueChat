import { useEffect, useState } from "react";

/** Reads the query of a link into a page (from the activity feed) once, then takes it off the address bar so a reload
 * or a later visit does not jump again. Reading stays pure: React StrictMode runs state initialisers twice in
 * development, and a read that also cleared the address bar left the second run without the link. */
export function useLinkParams(): URLSearchParams | null {
  const [params] = useState(() => {
    const read = new URLSearchParams(window.location.search);
    return [...read.keys()].length === 0 ? null : read;
  });
  useEffect(() => {
    if (params) window.history.replaceState(window.history.state, "", window.location.pathname + window.location.hash);
  }, [params]);
  return params;
}
