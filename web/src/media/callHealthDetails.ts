/**
 * "Call health" (T-699; Microsoft Support "Monitor call and meeting quality in Microsoft Teams", read 2026-12-15: "Identify and
 * troubleshoot issues during a Teams meeting or call in with call health metrics." … "Call health metrics update every 15 seconds."):
 * the numbers of my connection, read from the browser's getStats(), in four parts — network, audio, video and screen sharing.
 * Rates (bitrate, frame rate where the browser gives none) are the change since the previous reading.
 */

export interface Direction { packets: number | null; kbps: number | null; codec: string | null; fps: number | null; width: number | null; height: number | null }

export interface CallHealth {
  network: { rttMs: number | null; receivedLossPct: number | null; sendLimitKbps: number | null };
  audio: { sent: Direction; received: Direction & { jitterMs: number | null; lossPct: number | null } };
  video: { sent: Direction; received: Direction };
  screen: { sent: Direction; received: Direction };
}

/** Bytes and packets per stream at one reading, to turn the next reading's totals into rates. */
export type HealthTotals = Map<string, { bytes: number; at: number; packets: number; lost: number }>;

const empty = (): Direction => ({ packets: null, kbps: null, codec: null, fps: null, width: null, height: null });
const num = (value: unknown): number | null => (typeof value === "number" && Number.isFinite(value) ? value : null);

/**
 * One reading of call health. <paramref name="screenTracks"/> are the ids of the screen-sharing tracks (mine and received), which tell a
 * shared screen from a camera; <paramref name="previous"/> is what the last reading returned as totals.
 */
export function callHealthOf(report: RTCStatsReport, previous: HealthTotals | null, screenTracks: ReadonlySet<string>): { health: CallHealth; totals: HealthTotals } {
  const stats = new Map<string, Record<string, unknown>>();
  report.forEach((stat: Record<string, unknown>) => { if (typeof stat.id === "string") stats.set(stat.id, stat); });
  const health: CallHealth = {
    network: { rttMs: null, receivedLossPct: null, sendLimitKbps: null },
    audio: { sent: empty(), received: { ...empty(), jitterMs: null, lossPct: null } },
    video: { sent: empty(), received: empty() },
    screen: { sent: empty(), received: empty() },
  };
  const totals: HealthTotals = new Map();
  let received = 0;
  let lost = 0;
  let before = { received: 0, lost: 0 };
  const codecOf = (stat: Record<string, unknown>) => {
    const codec = typeof stat.codecId === "string" ? stats.get(stat.codecId) : undefined;
    return typeof codec?.mimeType === "string" ? codec.mimeType.replace(/^(audio|video)\//, "") : null;
  };
  const rate = (stat: Record<string, unknown>, bytesField: "bytesSent" | "bytesReceived") => {
    const id = String(stat.id);
    const bytes = num(stat[bytesField]) ?? 0;
    const at = num(stat.timestamp) ?? 0;
    const packets = num(stat.packetsSent) ?? num(stat.packetsReceived) ?? 0;
    const lostHere = Math.max(0, num(stat.packetsLost) ?? 0);
    totals.set(id, { bytes, at, packets, lost: lostHere });
    const last = previous?.get(id);
    if (last && bytesField === "bytesReceived") before = { received: before.received + last.packets, lost: before.lost + last.lost };
    return last && at > last.at ? Math.round(((bytes - last.bytes) * 8) / (at - last.at)) : null; // bytes per ms × 8 = kbit/s
  };
  for (const stat of stats.values()) {
    if (stat.type === "candidate-pair" && stat.nominated === true) {
      const rtt = num(stat.currentRoundTripTime);
      if (rtt !== null) health.network.rttMs = Math.round(rtt * 1000);
      const limit = num(stat.availableOutgoingBitrate);
      if (limit !== null) health.network.sendLimitKbps = Math.round(limit / 1000);
    }
    if (stat.type === "outbound-rtp") {
      const source = typeof stat.mediaSourceId === "string" ? stats.get(stat.mediaSourceId) : undefined;
      const isScreen = typeof source?.trackIdentifier === "string" && screenTracks.has(source.trackIdentifier);
      const into = stat.kind === "audio" ? health.audio.sent : isScreen ? health.screen.sent : health.video.sent;
      const kbps = rate(stat, "bytesSent");
      into.packets = (into.packets ?? 0) + (num(stat.packetsSent) ?? 0);
      into.kbps = kbps === null ? into.kbps : (into.kbps ?? 0) + kbps;
      into.codec ??= codecOf(stat);
      // Simulcast sends several layers: the largest one is what the best receivers get.
      const width = num(stat.frameWidth);
      if (width !== null && width >= (into.width ?? 0)) {
        into.width = width;
        into.height = num(stat.frameHeight);
        into.fps = num(stat.framesPerSecond);
      }
    }
    if (stat.type === "inbound-rtp") {
      const isScreen = typeof stat.trackIdentifier === "string" && screenTracks.has(stat.trackIdentifier);
      const into = stat.kind === "audio" ? health.audio.received : isScreen ? health.screen.received : health.video.received;
      const kbps = rate(stat, "bytesReceived");
      const packets = num(stat.packetsReceived) ?? 0;
      received += packets;
      lost += Math.max(0, num(stat.packetsLost) ?? 0);
      into.packets = (into.packets ?? 0) + packets;
      into.kbps = kbps === null ? into.kbps : (into.kbps ?? 0) + kbps;
      into.codec ??= codecOf(stat);
      const width = num(stat.frameWidth);
      if (width !== null && width >= (into.width ?? 0)) {
        into.width = width;
        into.height = num(stat.frameHeight);
        into.fps = num(stat.framesPerSecond);
      }
      if (stat.kind === "audio") {
        const jitter = num(stat.jitter);
        if (jitter !== null) health.audio.received.jitterMs = Math.max(health.audio.received.jitterMs ?? 0, Math.round(jitter * 1000));
      }
    }
  }
  // Loss since the previous reading, over everything received (network), and over the audio alone.
  const lossPct = (newReceived: number, newLost: number) => (newReceived + newLost > 0 ? Math.round((newLost / (newReceived + newLost)) * 1000) / 10 : null);
  if (previous) health.network.receivedLossPct = lossPct(received - before.received, Math.max(0, lost - before.lost));
  let audioNow = { received: 0, lost: 0 };
  let audioBefore = { received: 0, lost: 0 };
  for (const stat of stats.values()) {
    if (stat.type !== "inbound-rtp" || stat.kind !== "audio") continue;
    audioNow = { received: audioNow.received + (num(stat.packetsReceived) ?? 0), lost: audioNow.lost + Math.max(0, num(stat.packetsLost) ?? 0) };
    const last = previous?.get(String(stat.id));
    if (last) audioBefore = { received: audioBefore.received + last.packets, lost: audioBefore.lost + last.lost };
  }
  if (previous) health.audio.received.lossPct = lossPct(audioNow.received - audioBefore.received, Math.max(0, audioNow.lost - audioBefore.lost));
  return { health, totals };
}
