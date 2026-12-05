// Development-only: the real web call client against a CallLab media node (tests/phase0/web-meeting-lab.mjs).
// /preview.html?lab&signal=<ws url>&ticket=<ticket>&participant=<id>&role=0|2
import { useEffect, useState } from "react";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "../src/media/callConnection";
import { CallView } from "../src/media/CallView";

export function LabCall() {
  const query = new URLSearchParams(window.location.search);
  const [connection] = useState(() => new CallConnection(query.get("participant") ?? "", VIDEO_TILES, true));
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  useEffect(() => {
    (window as unknown as { labConnection: CallConnection }).labConnection = connection; // for tests/phase0/web-meeting-lab.mjs
    const unsubscribe = connection.subscribe(setSnapshot);
    void connection.join(query.get("signal") ?? "", query.get("ticket") ?? "").catch((e: unknown) => console.error("join failed", e));
    return () => { unsubscribe(); };
    // Joins once, when the page opens.
  }, []);
  if (!snapshot) return null;
  const role = query.get("role");
  return <CallView snapshot={snapshot} connection={connection} callId="lab" role={role === null ? null : Number(role)} permissions={31}
    onHangUp={() => connection.leave()} />;
}
