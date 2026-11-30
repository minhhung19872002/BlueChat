/** Reads the query of a link into a page (from the activity feed) once, then takes it off the address bar so a reload
 * or a later visit does not jump again. */
export function takeLinkParams(): URLSearchParams | null {
  const params = new URLSearchParams(window.location.search);
  if ([...params.keys()].length === 0) return null;
  window.history.replaceState(window.history.state, "", window.location.pathname + window.location.hash);
  return params;
}
