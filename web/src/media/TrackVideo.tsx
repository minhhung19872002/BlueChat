import { useEffect, useRef } from "react";

/** A received (or my own) picture. The same track may play in several places: it is one stream from the node. */
export function TrackVideo({ track, muted = false, label }: { track: MediaStreamTrack | MediaStream; muted?: boolean; label: string }) {
  const ref = useRef<HTMLVideoElement>(null);
  useEffect(() => {
    if (ref.current) ref.current.srcObject = track instanceof MediaStream ? track : new MediaStream([track]);
  }, [track]);
  return <video ref={ref} autoPlay playsInline muted={muted} aria-label={label} />;
}
