import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import type { CallConnection, CallSnapshot } from "./callConnection";
import { callHealthOf, type CallHealth, type Direction, type HealthTotals } from "./callHealthDetails";

/** How often the numbers are read again, as Teams does ("Call health metrics update every 15 seconds"). */
export const HEALTH_EVERY_MS = 15_000;

/** "Call health" beside the call (T-699): network, audio, video and screen sharing numbers of my connection. */
export function CallHealthPanel({ connection, snapshot, onClose }: { connection: Pick<CallConnection, "stats" | "localScreen">; snapshot: CallSnapshot; onClose: () => void }) {
  const { t } = useTranslation();
  const [health, setHealth] = useState<CallHealth | null>(null);
  const [failed, setFailed] = useState(false);
  // The ids of shared-screen tracks, mine and those I receive, tell a screen from a camera in the statistics.
  const screens = [connection.localScreen?.id, ...[...snapshot.video].filter(([key]) => key.startsWith("screen:")).map(([, track]) => track.id)]
    .filter((id): id is string => !!id).sort().join(",");
  useEffect(() => {
    let previous: HealthTotals | null = null;
    let live = true;
    const ids = new Set(screens ? screens.split(",") : []);
    const read = () => void Promise.resolve().then(() => connection.stats()).then((report) => {
      if (!live) return;
      const next = callHealthOf(report, previous, ids);
      previous = next.totals;
      setHealth(next.health);
      setFailed(false);
    }).catch(() => { if (live) setFailed(true); });
    read();
    // A first rate needs two readings: the second comes soon, then every 15 s.
    const soon = setTimeout(read, 2000);
    const timer = setInterval(read, HEALTH_EVERY_MS);
    return () => { live = false; clearTimeout(soon); clearInterval(timer); };
  }, [connection, screens]);
  const value = (n: number | null | undefined, unit = "") => (n === null || n === undefined ? "—" : `${n}${unit}`);
  const size = (d: Direction) => (d.width && d.height ? `${d.width}×${d.height}` : "—");
  const rows = (entries: [string, string][]) => <dl>{entries.map(([label, text]) => <div key={label}><dt>{label}</dt><dd>{text}</dd></div>)}</dl>;
  const video = (d: Direction, sent: boolean) => [
    [t(sent ? "health.sentFps" : "health.receivedFps"), value(d.fps)],
    [t(sent ? "health.sentSize" : "health.receivedSize"), size(d)],
    [t(sent ? "health.sentBitrate" : "health.receivedBitrate"), value(d.kbps, " kbps")],
    [t(sent ? "health.sentCodec" : "health.receivedCodec"), d.codec ?? "—"],
  ] as [string, string][];
  return (
    <aside className="bc-call-chat bc-call-health" aria-label={t("health.title")}>
      <header>
        <h2>{t("health.title")}</h2>
        <button type="button" onClick={onClose}>{t("call.dismiss")}</button>
      </header>
      <div className="bc-call-health-body">
        {!health ? <p role={failed ? "alert" : undefined}>{t(failed ? "health.unavailable" : "health.reading")}</p> : <>
          <section aria-label={t("health.network")}><h3>{t("health.network")}</h3>{rows([
            [t("health.rtt"), value(health.network.rttMs, " ms")],
            [t("health.receivedLoss"), value(health.network.receivedLossPct, "%")],
            [t("health.sendLimit"), value(health.network.sendLimitKbps, " kbps")],
          ])}</section>
          <section aria-label={t("health.audio")}><h3>{t("health.audio")}</h3>{rows([
            [t("health.sentBitrate"), value(health.audio.sent.kbps, " kbps")],
            [t("health.sentPackets"), value(health.audio.sent.packets)],
            [t("health.sentCodec"), health.audio.sent.codec ?? "—"],
            [t("health.jitter"), value(health.audio.received.jitterMs, " ms")],
            [t("health.receivedPackets"), value(health.audio.received.packets)],
            [t("health.receivedLoss"), value(health.audio.received.lossPct, "%")],
            [t("health.receivedCodec"), health.audio.received.codec ?? "—"],
          ])}</section>
          <section aria-label={t("health.video")}><h3>{t("health.video")}</h3>{rows([...video(health.video.sent, true), ...video(health.video.received, false)])}</section>
          <section aria-label={t("health.screen")}><h3>{t("health.screen")}</h3>{rows([...video(health.screen.sent, true), ...video(health.screen.received, false)])}</section>
          <p className="bc-call-health-note">{t("health.note")}</p>
        </>}
      </div>
    </aside>
  );
}
