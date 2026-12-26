// Development-only: the real web call client against a CallLab media node (tests/phase0/web-meeting-lab.mjs).
// /preview.html?lab&signal=<ws url>&ticket=<ticket>&participant=<id>&role=0|2
import { useEffect, useState } from "react";
import { CallConnection, VIDEO_TILES, type CallSnapshot } from "../src/media/callConnection";
import { CallView } from "../src/media/CallView";
import { PreJoin } from "../src/media/PreJoin";
import { E2eeSession, GroupKeys } from "../src/media/e2ee";

export function LabCall() {
  const query = new URLSearchParams(window.location.search);
  // Reconnecting asks CallLab for a new ticket for the same person (?user=).
  const [connection] = useState(() => new CallConnection(query.get("participant") ?? "", VIDEO_TILES, true, async () => {
    const lab = query.get("lab-url") ?? "http://127.0.0.1:5298/";
    const fresh = await (await fetch(`${lab}ticket?call=${query.get("call")}&name=${query.get("name")}&user=${query.get("participant")}&perm=${query.get("perm") ?? ""}`)).json() as { ticket: string };
    return { signalUrl: query.get("signal") ?? "", ticket: fresh.ticket };
  }));
  const [snapshot, setSnapshot] = useState<CallSnapshot | null>(null);
  useEffect(() => {
    (window as unknown as { labConnection: CallConnection }).labConnection = connection; // for tests/phase0/web-meeting-lab.mjs
    const unsubscribe = connection.subscribe(setSnapshot);
    const join = () => connection.join(query.get("signal") ?? "", query.get("ticket") ?? "").catch((e: unknown) => console.error("join failed", e));
    // ?e2ee: an end-to-end encrypted call (T-790); tests/phase0/e2ee-lab.mjs passes each page the other's public key.
    if (query.has("e2ee")) {
      void E2eeSession.create(query.get("call") ?? "lab").then((session) => {
        (window as unknown as { labE2ee: E2eeSession }).labE2ee = session;
        // ?group: a meeting's group key (T-791); the test plays the API, taking what this page hands out from labPublished.
        if (query.has("group")) {
          const lab = window as unknown as { labGroup: GroupKeys; labPublished: unknown };
          lab.labGroup = new GroupKeys(session, query.get("participant") ?? "", (epoch, keys) => { lab.labPublished = { epoch, keys }; return Promise.resolve(); });
        }
        connection.useEndToEnd(session);
        return join();
      });
    } else if (!query.has("prejoin")) void join(); // ?prejoin: through the screen before joining (BUG-335)
    return () => { unsubscribe(); };
    // Joins once, when the page opens.
  }, []);
  const [chosen, setChosen] = useState(!query.has("prejoin"));
  if (!chosen) {
    return <PreJoin title="Lab" onCancel={() => undefined} onJoin={(choice) => {
      setChosen(true);
      if (!choice.cameraOn) void connection.setCamera(false);
      void connection.join(query.get("signal") ?? "", query.get("ticket") ?? "", choice.media).then(() => { if (!choice.micOn) connection.setMic(false); });
    }} />;
  }
  if (!snapshot) return null;
  const role = query.get("role");
  return <CallView snapshot={snapshot} connection={connection} callId="lab" role={role === null ? null : Number(role)} permissions={31 | 1024 | 2048 | 4096}
    onHangUp={() => connection.leave()} />;
}
