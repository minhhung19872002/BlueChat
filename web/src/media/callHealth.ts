// Call health on my side (spec 9.3, T-166, T-167): how my connection is doing, and whether I am talking into a muted mic.
// Pure pieces here; the connection feeds them from getStats() and a WebAudio level meter.

export type Quality = "good" | "fair" | "poor";

/** What one getStats() round says about my connection to the node. */
export interface LinkSample {
  /** Round trip to the node, seconds (the selected candidate pair), when known. */
  rtt: number | null;
  /** Share of my packets lost on the way up (the node's receiver reports), 0–1, when known. */
  upLoss: number | null;
  /** Share of packets lost on the way down since the last sample, 0–1, when known. */
  downLoss: number | null;
}

/**
 * Good, fair or poor from round trip and loss, the usual marks for interactive media: up to 200 ms and 3 % stays good,
 * past 400 ms or 8 % is poor. The worst of the measures decides.
 */
export function qualityOf(sample: LinkSample): Quality | null {
  const loss = Math.max(sample.upLoss ?? 0, sample.downLoss ?? 0);
  if (sample.rtt === null && sample.upLoss === null && sample.downLoss === null) return null;
  if ((sample.rtt ?? 0) > 0.4 || loss > 0.08) return "poor";
  if ((sample.rtt ?? 0) > 0.2 || loss > 0.03) return "fair";
  return "good";
}

/** Reads a getStats() report into a sample; down loss is the change since the previous totals. */
export function sampleOf(report: RTCStatsReport, previous: { received: number; lost: number } | null): { sample: LinkSample; totals: { received: number; lost: number } } {
  let rtt: number | null = null;
  let upLoss: number | null = null;
  let received = 0;
  let lost = 0;
  report.forEach((stat: Record<string, unknown>) => {
    if (stat.type === "candidate-pair" && stat.nominated === true && typeof stat.currentRoundTripTime === "number") rtt = stat.currentRoundTripTime;
    if (stat.type === "remote-inbound-rtp" && typeof stat.fractionLost === "number") upLoss = Math.max(upLoss ?? 0, stat.fractionLost);
    if (stat.type === "inbound-rtp") {
      received += typeof stat.packetsReceived === "number" ? stat.packetsReceived : 0;
      lost += typeof stat.packetsLost === "number" ? Math.max(0, stat.packetsLost) : 0;
    }
  });
  const newReceived = previous ? received - previous.received : 0;
  const newLost = previous ? lost - previous.lost : 0;
  const downLoss = previous && newReceived + newLost > 0 ? Math.max(0, newLost) / (newReceived + Math.max(0, newLost)) : null;
  return { sample: { rtt, upLoss, downLoss }, totals: { received, lost } };
}

/** What else one getStats() round says, for the call quality report (T-242): jitter and packets of the audio I receive,
 * and how I am connected to the node (the selected pair's local candidate). */
export interface StreamSample {
  jitter: number | null;
  audioPackets: number;
  connection: "udp" | "tcp" | "relay" | null;
  /** The kind of network under the connection (spec 10.2 "dây/Wi-Fi/di động"), when the browser tells. */
  network?: NetworkKind | null;
  /** Totals of the video received (cameras and shared screens): packets, packets lost, frames received and dropped (null when
   * the browser does not count frames). */
  video?: VideoTotals;
}

export type NetworkKind = "wired" | "wifi" | "mobile" | "vpn";

/**
 * The kind of network: Chromium names it on the selected local candidate (`networkType`, a non-standard field: "ethernet", "wifi",
 * "cellular", "vpn", "unknown"); otherwise the Network Information API (`navigator.connection.type`, Chromium on Android). Firefox and
 * Safari give neither: null, reported as unknown.
 */
export function networkOf(candidateType: unknown, connectionType: unknown): NetworkKind | null {
  const kind = (value: unknown): NetworkKind | null =>
    value === "ethernet" ? "wired" : value === "wifi" ? "wifi" : value === "cellular" || value === "wimax" ? "mobile" : value === "vpn" ? "vpn" : null;
  return kind(candidateType) ?? kind(connectionType);
}

const connectionType = (): unknown => (typeof navigator === "undefined" ? undefined : (navigator as { connection?: { type?: unknown } }).connection?.type);

/** Freezes: webrtc-stats `freezeCount` and `totalFreezesDuration` (seconds) of the received video, null when not counted. */
export interface VideoTotals { packets: number; lost: number; frames: number | null; dropped: number | null; freezes?: number | null; freezeSeconds?: number | null }

export function streamOf(report: RTCStatsReport): StreamSample {
  let jitter: number | null = null;
  let audioPackets = 0;
  let localId: string | null = null;
  const video: VideoTotals = { packets: 0, lost: 0, frames: null, dropped: null, freezes: null, freezeSeconds: null };
  const candidates = new Map<string, Record<string, unknown>>();
  report.forEach((stat: Record<string, unknown>) => {
    if (stat.type === "inbound-rtp" && stat.kind === "video") {
      video.packets += typeof stat.packetsReceived === "number" ? stat.packetsReceived : 0;
      video.lost += typeof stat.packetsLost === "number" ? Math.max(0, stat.packetsLost) : 0;
      if (typeof stat.framesReceived === "number" && typeof stat.framesDropped === "number") {
        video.frames = (video.frames ?? 0) + stat.framesReceived;
        video.dropped = (video.dropped ?? 0) + stat.framesDropped;
      }
      if (typeof stat.freezeCount === "number" && typeof stat.totalFreezesDuration === "number") {
        video.freezes = (video.freezes ?? 0) + stat.freezeCount;
        video.freezeSeconds = (video.freezeSeconds ?? 0) + stat.totalFreezesDuration;
      }
    }
    if (stat.type === "inbound-rtp" && stat.kind === "audio") {
      if (typeof stat.jitter === "number") jitter = Math.max(jitter ?? 0, stat.jitter);
      audioPackets += typeof stat.packetsReceived === "number" ? stat.packetsReceived : 0;
    }
    if (stat.type === "candidate-pair" && stat.nominated === true && typeof stat.localCandidateId === "string") localId = stat.localCandidateId;
    if (stat.type === "local-candidate" && typeof stat.id === "string") candidates.set(stat.id, stat);
  });
  const local = localId ? candidates.get(localId) : undefined;
  const connection = !local ? null : local.candidateType === "relay" ? "relay" : local.protocol === "tcp" ? "tcp" : "udp";
  const network = networkOf(local?.networkType, connectionType());
  return { jitter, audioPackets, connection, network, video };
}

/** One minute (or the rest of a call) of my connection, as reported to the API (T-242, docs/00 D53). */
export interface QualitySummary {
  from: string; to: string;
  /** Audio packets received in the window. */
  audioPackets: number;
  rttMsAvg: number | null; rttMsMax: number | null;
  lossUpAvg: number | null; lossDownAvg: number | null;
  jitterMsAvg: number | null;
  connection: "udp" | "tcp" | "relay" | null;
  network: NetworkKind | null;
  /** Video received in the window (docs/00 D53): packets, share of frames not shown, share of packets lost. */
  videoPackets: number;
  videoFrameLossAvg: number | null;
  videoLossAvg: number | null;
  /** Times the received video froze in the window and for how long (ms), null when the browser does not count. */
  videoFreezes: number | null;
  videoFreezeMs: number | null;
}

/** The window's video: counters only grow, so the change since its start. */
function videoDelta(start: VideoTotals | null, now: VideoTotals | null):
  Pick<QualitySummary, "videoPackets" | "videoFrameLossAvg" | "videoLossAvg" | "videoFreezes" | "videoFreezeMs"> {
  if (!start || !now) return { videoPackets: 0, videoFrameLossAvg: null, videoLossAvg: null, videoFreezes: null, videoFreezeMs: null };
  // A stream that ends (someone leaves) takes its counts with it: the change is never below zero.
  const counted = now.freezes != null && start.freezes != null && now.freezeSeconds != null && start.freezeSeconds != null;
  const packets = Math.max(0, now.packets - start.packets);
  const lost = Math.max(0, now.lost - start.lost);
  const frames = now.frames !== null && start.frames !== null ? Math.max(0, now.frames - start.frames) : 0;
  const dropped = now.dropped !== null && start.dropped !== null ? Math.max(0, now.dropped - start.dropped) : 0;
  return {
    videoPackets: packets,
    videoFrameLossAvg: frames > 0 ? Math.min(1, dropped / frames) : null,
    videoLossAvg: packets + lost > 0 ? lost / (packets + lost) : null,
    videoFreezes: counted ? Math.max(0, now.freezes! - start.freezes!) : null,
    videoFreezeMs: counted ? Math.round(Math.max(0, now.freezeSeconds! - start.freezeSeconds!) * 1000) : null,
  };
}

/** Gathers 2-second samples into a summary every <see cref="QualityWindow.Length"/> samples (one minute). */
export class QualityWindow {
  static readonly Length = 30;
  private rtts: number[] = [];
  private ups: number[] = [];
  private downs: number[] = [];
  private jitters: number[] = [];
  private packetsAtStart: number | null = null;
  private packetsNow = 0;
  private connection: StreamSample["connection"] = null;
  private network: NetworkKind | null = null;
  private videoAtStart: VideoTotals | null = null;
  private videoNow: VideoTotals | null = null;
  private from: Date | null = null;
  private count = 0;

  /** Feeds one round; returns a summary when the window is full. */
  feed(link: LinkSample, stream: StreamSample, at: Date): QualitySummary | null {
    this.from ??= at;
    this.packetsAtStart ??= stream.audioPackets;
    this.packetsNow = stream.audioPackets;
    if (link.rtt !== null) this.rtts.push(link.rtt * 1000);
    if (link.upLoss !== null) this.ups.push(link.upLoss);
    if (link.downLoss !== null) this.downs.push(link.downLoss);
    if (stream.jitter !== null) this.jitters.push(stream.jitter * 1000);
    this.connection = stream.connection ?? this.connection;
    this.network = stream.network ?? this.network;
    if (stream.video) {
      this.videoAtStart ??= stream.video;
      this.videoNow = stream.video;
    }
    return ++this.count >= QualityWindow.Length ? this.flush(at) : null;
  }

  /** What was gathered so far (the call ends), or null when nothing was. */
  flush(at: Date): QualitySummary | null {
    if (this.from === null) return null;
    const avg = (v: number[]) => (v.length ? v.reduce((a, b) => a + b, 0) / v.length : null);
    const summary: QualitySummary = {
      from: this.from.toISOString(), to: at.toISOString(), audioPackets: Math.max(0, this.packetsNow - (this.packetsAtStart ?? 0)),
      rttMsAvg: avg(this.rtts), rttMsMax: this.rtts.length ? Math.max(...this.rtts) : null, lossUpAvg: avg(this.ups), lossDownAvg: avg(this.downs),
      jitterMsAvg: avg(this.jitters), connection: this.connection, network: this.network, ...videoDelta(this.videoAtStart, this.videoNow),
    };
    this.rtts = []; this.ups = []; this.downs = []; this.jitters = [];
    this.packetsAtStart = this.packetsNow;
    this.videoAtStart = this.videoNow;
    this.from = null;
    this.count = 0;
    return summary;
  }
}

/**
 * "You're muted" (T-167): true once my microphone has heard speech for a while while I am muted, false again when I unmute
 * or stay quiet. Levels are RMS 0–1 from the analyser, fed with their time in milliseconds.
 */
export class MutedSpeechDetector {
  static readonly Threshold = 0.02; // RMS after the browser's gain control: quiet speech, above a quiet room
  static readonly SpeakFor = 600;
  static readonly QuietFor = 2000;
  /** How long speech must last before it counts; the hand detector (T-378) waits longer than the muted one. */
  constructor(private readonly speakFor = MutedSpeechDetector.SpeakFor) {}
  private loudSince: number | null = null;
  private quietSince: number | null = null;
  private on = false;

  /** Returns whether to show the notice now; "muted" is the condition under which speech counts (my hand up, for T-378). */
  feed(level: number, muted: boolean, now: number): boolean {
    if (!muted) {
      this.loudSince = null;
      this.quietSince = null;
      this.on = false;
      return false;
    }
    if (level >= MutedSpeechDetector.Threshold) {
      this.quietSince = null;
      this.loudSince ??= now;
      if (now - this.loudSince >= this.speakFor) this.on = true;
    } else {
      this.loudSince = null;
      this.quietSince ??= now;
      if (this.on && now - this.quietSince >= MutedSpeechDetector.QuietFor) this.on = false;
    }
    return this.on;
  }
}
