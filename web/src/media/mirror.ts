import { useCallback, useState } from "react";

const KEY = "bc.call.mirror";

/**
 * Whether my own video is shown mirrored to me (T-356), as in a mirror; on unless turned off on this device. Only my own view changes:
 * others always see my camera as it is.
 */
export function useMirror(): [boolean, (on: boolean) => void] {
  const [mirrored, setMirrored] = useState(() => localStorage.getItem(KEY) !== "0");
  const set = useCallback((on: boolean) => {
    setMirrored(on);
    localStorage.setItem(KEY, on ? "1" : "0");
  }, []);
  return [mirrored, set];
}
