import { useEffect, useRef } from "react";

/**
 * The microphone volume indicator (T-333; Microsoft Support "What's new in Microsoft Teams Public Preview": "The new mic volume indicator
 * in Teams meetings helps you see your audio levels in real time"): a bar under the mic button that follows my own level.
 */
export function MicLevel({ subscribe }: { subscribe: (listener: (level: number) => void) => () => void }) {
  const bar = useRef<HTMLSpanElement>(null);
  useEffect(() => subscribe((level) => {
    if (bar.current) bar.current.style.transform = `scaleX(${level.toFixed(2)})`;
  }), [subscribe]);
  return <span className="bc-call-miclevel" aria-hidden="true"><span ref={bar} /></span>;
}
