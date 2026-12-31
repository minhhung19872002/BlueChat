// @bluechat/media-client (spec §6.8, docs/00 D33): one RTCPeerConnection to the media node. My microphone and camera go
// up on the first audio and video sections; every section brings one "slot" down (three audio slots for the loudest
// others, one video slot per visible tile). The node says which participant each slot carries; tiles follow that.

import type { VideoLimits } from "../api/calls";
import { micConstraints, readDevicePrefs, saveDevicePrefs, withMusicBitrate, type DevicePrefs } from "./devicePrefs";
import { touchPrefs, touchUp, type CameraTouch, type Touch } from "./cameraTouch";
import { efficiencyOn } from "./efficiency";
import { frameTransform, type E2eeSession } from "./e2ee";
import { openDevices, troubleOf, type DeviceTrouble } from "./openDevices";

/** The browser runs frame transforms in a worker (RTCRtpScriptTransform); otherwise Chromium's encoded streams (T-790). */
declare const RTCRtpScriptTransform: { new (worker: Worker, options: unknown): unknown } | undefined;
const scriptTransforms = typeof RTCRtpScriptTransform !== "undefined";

/** Opus for speech: about the browser's own default (T-500). */
const SPEECH_BITRATE = 32_000;

/**
 * How my camera and screen go out (T-670): 720p at most by default; a town hall's events policy may allow 1080p and a higher bitrate.
 * The camera's full-size simulcast layer and the screen get the bitrate; null leaves the screen's to the browser.
 */
/**
 * My meeting policy's media bit rate (T-756; Set-CsTeamsMeetingPolicy MediaBitRateKb, "the media bit rate for audio/video/app sharing
 * transmissions in meetings"): the lower of a stream's own rate and the cap, in bit/s; no cap leaves the stream's rate as it is.
 */
export function capBitrate(rate: number | undefined, capKbps: number | null | undefined): number | undefined {
  if (!capKbps) return rate;
  return rate === undefined ? capKbps * 1000 : Math.min(rate, capKbps * 1000);
}

export function videoPlan(limits: VideoLimits | null, efficient: boolean = efficiencyOn()): { camera: MediaTrackConstraints; cameraBitrate: number; screenHeight: number | null; screenBitrate: number | null } {
  const sharp = limits?.maxHeight === 1080;
  const high = limits?.highBitrate === true;
  // Efficiency mode (T-748): the camera at 360p, 15 frames a second.
  if (efficient) {
    return { camera: { width: { ideal: 640 }, height: { ideal: 360 }, frameRate: { ideal: 15 } }, cameraBitrate: 500_000,
      screenHeight: limits ? limits.maxHeight : null, screenBitrate: null };
  }
  return {
    camera: sharp ? { width: { ideal: 1920 }, height: { ideal: 1080 } } : { width: { ideal: 1280 }, height: { ideal: 720 } },
    cameraBitrate: sharp ? (high ? 4_000_000 : 2_500_000) : (high ? 2_500_000 : 1_200_000),
    screenHeight: limits ? limits.maxHeight : null,
    screenBitrate: limits && high ? (sharp ? 6_000_000 : 4_000_000) : null,
  };
}
import { MutedSpeechDetector, QualityWindow, qualityOf, sampleOf, streamOf, type Quality, type QualitySummary } from "./callHealth";


/**
 * How a town hall's audience sees shared content (T-502; Microsoft Support "Manage what attendees see in Microsoft Teams", read 2026-12-14,
 * "Focus on content"): "Speaker focus", "Content focus" or "Content only".
 */

/** The others in the call; an attendee whose name the meeting hides from other attendees comes without one and shows as one (T-507). */
export function namedRoster(participants: CallParticipant[], self: string, hidden: string): CallParticipant[] {
  return participants.filter((p) => p.id !== self).map((p) => (p.name ? p : { ...p, name: hidden, nameHidden: true }));
}

export const STAGE_LAYOUTS = ["speakers", "content", "contentOnly"] as const;
export type StageLayout = typeof STAGE_LAYOUTS[number];
/**
 * A town hall's speaker layouts while nothing is shared (T-854; Microsoft Support "Manage what attendees see in Microsoft Teams": Classic
 * "Shows the presenter's full camera view."; Dynamic "Arranges presenter videos dynamically as presenters are added."). Panelist needs the
 * video background removed, which BlueChat does not do (T-302).
 */
export const SPEAKER_LAYOUTS = ["classic", "dynamic"] as const;
export type SpeakerLayout = typeof SPEAKER_LAYOUTS[number];
export interface CallParticipant { id: string; name: string; nameHidden?: boolean }

/** One finished real-time text message (T-639): who typed it (a node id) and what. */
export interface RttLine { participant: string; text: string }

/** "RTT messages have a 2,000-character limit" (T-639). */
export const MAX_RTT_TEXT = 2000;
/** While I type, the node leaves out what comes within 50 ms of the last piece: mine go at least this far apart (BUG-299). */
export const RTT_GAP_MS = 100;

/** A comment of a town hall's attendee chat (T-647): numbered by the node; an attendee's name is empty where names are hidden. */
export interface CommentLine { id: number; participant: string; name: string; text: string; at: number }

/** "Attendees can only send up to 200 characters of text and emojis"; "only the last 200 messages" are shown (T-647). */
export const MAX_COMMENT = 200;
export const MAX_COMMENTS = 200;

/** A comment as the node takes it: one line, trimmed, at most {@link MAX_COMMENT} characters; null when empty or too long. */
export function cleanComment(text: string): string | null {
  const line = text.split(/[\r\n]+/).map((part) => part.trim()).filter(Boolean).join(" ").trim();
  return line && Array.from(line).length <= MAX_COMMENT ? line : null;
}

function commentOf(value: unknown): CommentLine | null {
  if (!value || typeof value !== "object") return null;
  const item = value as Record<string, unknown>;
  return typeof item.id === "number" && typeof item.participant === "string" && typeof item.name === "string" && typeof item.text === "string"
    && typeof item.at === "number" ? { id: item.id, participant: item.participant, name: item.name, text: item.text, at: item.at } : null;
}

/** BlueChat's reactions (T-155): the node accepts only these names. */
export const REACTIONS = ["like", "love", "applause", "laugh", "wow"] as const;
export type Reaction = (typeof REACTIONS)[number];

/** One stroke on a shared screen (T-366): points are x,y pairs from 0 to MARK_SCALE across the screen; color is a pen 0–4. */
export interface ScreenMark { participant: string; id: string; color: number; points: number[] }
export const MARK_SCALE = 10_000;
export const MARK_PENS = 5;
/** The node takes at most this many points in one stroke; a longer one goes in pieces. */
export const MAX_MARK_POINTS = 256;

/** A reaction flying over the call for a few seconds. */
export interface FlyingReaction { key: number; participant: string; reaction: string }

/** Video slots each connection opens (D33: one per visible tile; the shared screen takes one of them). */
export const VIDEO_TILES = 4;
/** People a page of the grid may show (T-375), each with a slot (one more for a shared screen when more than four). */
export const PAGE_SIZES = [4, 9, 16, 49] as const;
/**
 * "Large gallery" (T-730; Microsoft Support "Customize your meeting view in Microsoft Teams", read 2026-12-16: it shows "more than 49
 * participants" with "navigation controls < >", available "when at least ten people have their cameras turned on"): 49 to a page.
 */
export const LARGE_GALLERY = 49;
export const LARGE_GALLERY_CAMERAS = 10;
export type PageSize = (typeof PAGE_SIZES)[number];
/** The slots a page of this size needs. */
export const slotsFor = (perPage: PageSize): number => (perPage === 4 ? VIDEO_TILES : perPage + 1);

/** How long a reaction stays on screen. */
export const REACTION_MS = 3000;

/** Where a presenter's video sits beside their content, and its width in % (T-717); the media node takes 10–50. */
export type BesideSide = "left" | "right";
export const BESIDE_MIN = 10, BESIDE_MAX = 50, BESIDE_DEFAULT = 28;

export interface CallSnapshot {
  state: "connecting" | "connected" | "reconnecting" | "closed";
  participants: CallParticipant[];
  /** Video slot track per participant shown, by participant id. */
  video: Map<string, MediaStreamTrack>;
  /** The three audio slots' tracks: all of them play (the node fills them with the loudest others). */
  audio: MediaStreamTrack[];
  /** Who each audio slot carries now, by track id (T-587), from the node's "slots". */
  audioOwners?: Map<string, string>;
  speaker: string | null;
  /** I spoke with my hand raised and the microphone on (T-378): the view offers to lower it. */
  spokeWithHandUp?: boolean;
  micOn: boolean;
  cameraOn: boolean;
  /** Others sharing a screen now (from the node's "screens"). */
  sharing: string[];
  /** Who started sharing and so ended my sharing (T-959), until I close the notice or share again. */
  shareTakenBy?: string | null;
  /** My own screen is being shared. */
  sharingScreen: boolean;
  /** ...with its sound, mixed into my microphone's track. */
  sharingSound: boolean;
  /** What I share is a video from my files on stage (T-821). */
  sharingVideo?: boolean;
  /** My share is paused (T-851): others keep seeing its last frame while I change my content. */
  sharePaused?: boolean;
  /** The browser gave the shared screen's sound, so it can be turned on and off while sharing (T-734). */
  canShareSound?: boolean;
  /** I put the call on hold (T-137). */
  onHold: boolean;
  /** Others who put the call on hold. */
  held: string[];
  /** What I may send now when the node changed it during the meeting (role or options, T-152); null: as my ticket says. */
  permissions: number | null;
  /** An organiser or presenter muted me (T-164): unmuting tells the node. */
  mutedByOthers: boolean;
  /** Why the node closed my connection: "removed" from the meeting, "ended" for everyone, "replaced" by my other device. */
  closedReason: string | null;
  /** Raised hands, first raised first, me included (T-154). */
  hands: string[];
  /** Reactions on screen now (T-155). */
  reactions: FlyingReaction[];
  /** Others' microphone and camera as they say (T-157), by participant id. */
  states: Record<string, { mic: boolean; camera: boolean; beside?: boolean; side?: BesideSide; size?: number }>;
  /** In the spotlight for everyone, first come first (T-162, T-1024). */
  spotlights: string[];
  /** Whose shared screen takes marks now (T-366), and the strokes on it. */
  annotation: string | null;
  marks: ScreenMark[];
  /** Laser pointers on the shared screen now (T-789), by person: where, 0–MARK_SCALE. */
  lasers?: Record<string, { x: number; y: number; color: number }>;
  /** Who a town hall's audience sees (T-334); null: everyone on stage. */
  onScreen: string[] | null;
  /** While I share: my video beside my content for everyone (T-503), on which side and how wide in % (T-717). */
  besideContent?: boolean;
  besideSide?: BesideSide;
  besideSize?: number;
  /** How a town hall's audience sees shared content, chosen by a producer (T-502); null until chosen. */
  stageLayout?: StageLayout | null;
  /** Who chose it last (T-506). */
  stageLayoutBy?: string | null;
  /** The speaker layout producers chose for when nothing is shared (T-854), and by whom. */
  speakerLayout?: SpeakerLayout | null;
  speakerLayoutBy?: string | null;
  /** My connection to the node (T-166), from its round trip and loss; null until measured. */
  quality: Quality | null;
  /** My microphone hears me talking while I am muted (T-167). */
  talkingWhileMuted: boolean;
  /** High-fidelity music mode on my microphone (T-499, T-500). */
  musicMode?: boolean;
  /** An end-to-end encrypted call (T-790): the security code once both keys are known. */
  e2eeCode?: string | null;
  /** The node says the call is being recorded (T-174): what a guest, who gets no call events, goes by (BUG-118). */
  recording: boolean;
  /** Real-time text is on for everyone (T-639), what others are typing now, and the messages so far (mine too), oldest first. */
  rtt?: boolean;
  rttDrafts?: Record<string, string>;
  rttFeed?: RttLine[];
  /** A town hall's attendee chat (T-647), oldest first. */
  comments?: CommentLine[];
  /** A device stopped working during the call (unplugged, taken by another app) (T-167). */
  deviceProblem: "microphone" | "camera" | null;
  /** Why my microphone or camera did not open when asked for (BUG-335), until it does or I close the notice. */
  micTrouble?: DeviceTrouble | null;
  cameraTrouble?: DeviceTrouble | null;
  error: string | null;
}

interface SlotInfo { ssrc: number; participant?: string | null }

/** Ssrc per mid of the node's answer (each section carries one slot stream, a=ssrc). */
export function slotSsrcsByMid(sdp: string): Map<string, number> {
  const result = new Map<string, number>();
  let mid: string | null = null;
  for (const line of sdp.split(/\r?\n/)) {
    if (line.startsWith("m=")) mid = null;
    else if (line.startsWith("a=mid:")) mid = line.slice(6).trim();
    else if (mid !== null && line.startsWith("a=ssrc:") && !result.has(mid)) result.set(mid, Number(line.slice(7).split(" ")[0]));
  }
  return result;
}

/** The simulcast layer a tile needs: one tile fills the screen (full), up to four share it (half), more are small (quarter). */
export function layerFor(tilesShown: number): number {
  return tilesShown <= 1 ? 2 : tilesShown <= 4 ? 1 : 0;
}

export class CallConnection {
  private pc: RTCPeerConnection;
  private ws: WebSocket | null = null;
  private media: MediaStream | null = null;
  private listeners = new Set<(s: CallSnapshot) => void>();
  private captionListeners = new Set<(sequence: number, text: string) => void>();
  private slotTracks = new Map<number, MediaStreamTrack>(); // slot ssrc → remote track
  private videoSlots: SlotInfo[] = [];
  private audioSlots: SlotInfo[] = [];
  private snapshot: CallSnapshot;
  private cameraSender: RTCRtpSender | null = null;
  private screenTransceiver: RTCRtpTransceiver | null = null;
  /** My camera as it is sent: its own track, or that track touched up (T-989). */
  private camera: MediaStreamTrack | null = null;
  /** My camera's own track, the one that is opened and stopped. */
  private openedCamera: MediaStreamTrack | null = null;
  private touch: CameraTouch | null = null;
  private screen: MediaStreamTrack | null = null;
  private plan = videoPlan(null);

  /** My policy's cap per stream in kbit/s (T-756); null for none. */
  private bitRateCap: number | null = null;

  /** A town hall's limits (T-670) and my policy's bit rate cap (T-756), given before joining. */
  setVideoLimits(limits: VideoLimits | null, bitRateKb: number | null = null): void {
    this.plan = videoPlan(limits);
    this.bitRateCap = bitRateKb;
  }
  private audioSender: RTCRtpSender | null = null;
  private screenSound: { system: MediaStreamTrack; mix: AudioMix } | null = null;

  /**
   * @param renew a new ticket for this call (the API's ticket endpoint): with it the connection comes back by itself after
   * the signalling or the network is lost (spec 9.3 "kết nối lại").
   */
  constructor(private readonly self: string, private tiles: number, video: boolean,
    private readonly renew?: () => Promise<{ signalUrl: string; ticket: string }>) {
    this.pc = this.newPeer();
    this.snapshot = { state: "connecting", participants: [], video: new Map(), audio: [], speaker: null, micOn: true, cameraOn: video, error: null,
      sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [], permissions: null, mutedByOthers: false, closedReason: null,
      hands: [], reactions: [], states: {}, spotlights: [], annotation: null, marks: [], onScreen: null, quality: null, talkingWhileMuted: false, deviceProblem: null, recording: false,
      musicMode: readDevicePrefs().musicMode };
  }

  private leaving = false;
  private reconnecting = false;

  private e2ee: E2eeSession | null = null;
  private e2eeWorker: Worker | null = null;
  private readonly secured = new WeakSet<RTCRtpSender | RTCRtpReceiver>();

  /**
   * Makes this an end-to-end encrypted call (T-790), before joining: every frame I send is encrypted with the call's key and every
   * frame I receive decrypted; until the other person's key is known nothing goes through.
   */
  useEndToEnd(session: E2eeSession): void {
    this.e2ee = session;
    if (scriptTransforms) {
      this.e2eeWorker = new Worker(new URL("./e2eeWorker.ts", import.meta.url), { type: "module" });
    } else {
      // Encoded streams have to be asked for when the peer connection is made.
      this.pc.close();
      this.pc = this.newPeer();
    }
    const share = () => {
      this.e2eeWorker?.postMessage({ send: session.sendEpoch, keys: [...session.keys] });
      this.update({ e2eeCode: session.code });
    };
    session.onChange(share);
    if (session.key) share();
  }

  /** Puts every sender and receiver not yet covered through the frame transform. */
  private secure(): void {
    const session = this.e2ee;
    if (!session) return;
    // No redundant audio (RED): the node rewrites RED's block headers and takes the primary block out for some receivers, which it
    // cannot do inside an encrypted frame. Plain Opus only.
    const opus = (RTCRtpReceiver.getCapabilities?.("audio")?.codecs ?? []).filter((codec) => codec.mimeType.toLowerCase() !== "audio/red");
    for (const transceiver of this.pc.getTransceivers()) {
      const kind = transceiver.receiver.track.kind === "audio" ? "audio" : "video";
      if (kind === "audio" && opus.length > 0 && !this.secured.has(transceiver.receiver)) transceiver.setCodecPreferences(opus);
      for (const [endpoint, side] of [[transceiver.sender, "send"], [transceiver.receiver, "receive"]] as const) {
        if (this.secured.has(endpoint)) continue;
        this.secured.add(endpoint);
        if (this.e2eeWorker) {
          (endpoint as unknown as { transform: unknown }).transform = new RTCRtpScriptTransform!(this.e2eeWorker, { side, kind });
        } else {
          const streams = (endpoint as unknown as { createEncodedStreams: () => { readable: ReadableStream; writable: WritableStream } }).createEncodedStreams();
          void streams.readable.pipeThrough(frameTransform(side, kind, () => ({ send: session.sendEpoch, keys: session.keys }))).pipeTo(streams.writable).catch(() => undefined);
        }
      }
    }
  }

  private newPeer(): RTCPeerConnection {
    const pc = new RTCPeerConnection({ bundlePolicy: "max-bundle", rtcpMuxPolicy: "require",
      ...(this.e2ee && !scriptTransforms ? { encodedInsertableStreams: true } : {}) } as RTCConfiguration);
    pc.onconnectionstatechange = () => {
      if (pc !== this.pc) return;
      const s = pc.connectionState;
      if (s === "connected") this.update({ state: "connected" });
      else if (s === "disconnected") this.update({ state: "reconnecting" });
      else if (s === "failed") {
        this.update({ state: "reconnecting" });
        // Media lost but signalling alive (a network change): new ICE credentials on the same session (RFC 8445 §9).
        if (this.ws?.readyState === WebSocket.OPEN) void this.restartIce();
      }
    };
    pc.ontrack = () => this.mapTracks();
    return pc;
  }

  /**
   * More video slots for a bigger grid (T-375): new receive-only sections and a new offer; the node opens a slot for each (D33: only
   * growing needs a renegotiation). Fewer tiles keep the slots, unused.
   */
  async useTiles(count: number): Promise<void> {
    if (count <= this.tiles) return;
    const more = count - this.tiles;
    this.tiles = count;
    if (!this.slotsOpened && !this.pc.localDescription) return; // not connecting yet: connect() opens them all
    for (let i = 0; i < more; i++) this.pc.addTransceiver("video", { direction: "recvonly" });
    this.secure();
    await this.negotiate();
    this.watch();
  }

  /** connect() has made the sections for {@link tiles} on this peer connection; more are added one by one from then on. */
  private slotsOpened = false;
  /** An offer is being made or waits for its answer, and whether another one is wanted after it. */
  private offering = false;
  private offerAgain = false;

  /**
   * One offer at a time (BUG-275): an answer fits only the offer it was made for, so what changes meanwhile (more slots, new ICE
   * credentials) goes out in one more offer once the answer is in.
   */
  private async negotiate(): Promise<void> {
    if (this.ws?.readyState !== WebSocket.OPEN) return; // connect() offers everything once the socket is open
    if (this.offering) {
      this.offerAgain = true;
      return;
    }
    const pc = this.pc;
    this.offering = true;
    try {
      await pc.setLocalDescription(await pc.createOffer());
    } catch (failure) {
      if (pc === this.pc) this.offering = false;
      throw failure;
    }
    if (pc !== this.pc) return; // reconnecting on a new peer connection meanwhile
    this.send({ type: "offer", sdp: pc.localDescription?.sdp, screen: this.screenTransceiver?.mid ?? undefined });
  }

  /** The offer was answered or refused: the next one, if something changed since. */
  private async negotiated(): Promise<void> {
    this.offering = false;
    if (!this.offerAgain) return;
    this.offerAgain = false;
    await this.negotiate();
  }

  /**
   * After a refused offer the slots it asked for have no section: they go, or every later offer (an ICE restart too) would ask for
   * them and be refused again (BUG-275). A first offer that was refused keeps everything: there is nothing to go back to.
   */
  private dropRefusedSlots(): void {
    if (!this.pc.remoteDescription) return;
    for (const transceiver of this.pc.getTransceivers()) {
      if (transceiver.mid !== null || transceiver.direction !== "recvonly" || transceiver.receiver.track.kind !== "video") continue;
      transceiver.stop();
      this.tiles--;
    }
    this.watch();
  }

  private async restartIce(): Promise<void> {
    this.pc.restartIce();
    await this.negotiate();
  }

  subscribe(listener: (s: CallSnapshot) => void): () => void {
    this.listeners.add(listener);
    listener(this.snapshot);
    return () => this.listeners.delete(listener);
  }

  /** Each caption of the meeting's captioner as it comes (T-1038), for people without an account here too. */
  onCaption = (listener: (sequence: number, text: string) => void): (() => void) => {
    this.captionListeners.add(listener);
    return () => { this.captionListeners.delete(listener); };
  };

  /**
   * Opens the camera/microphone and joins through the node's signalling WebSocket. Neither has to open (BUG-335): I listen and watch,
   * and turning one on later opens it then.
   * @param media what was opened before joining, with or without either.
   * @param microphone false: do not ask for one (not mine to use in this meeting).
   */
  async join(signalUrl: string, ticket: string, media?: MediaStream, microphone = true): Promise<void> {
    // Echo cancellation, noise suppression and gain control are the browser's (spec §6.8).
    const opened = media ? { media, mic: null, camera: null }
      : await openDevices(microphone && micConstraints(readDevicePrefs()), this.snapshot.cameraOn && this.plan.camera);
    this.media = opened.media;
    const audio = this.media.getAudioTracks()[0];
    const camera = this.media.getVideoTracks()[0] ?? null;
    // A camera opened before joining follows the call's limits.
    if (media && camera) await camera.applyConstraints(this.plan.camera).catch(() => undefined);
    this.takeCamera(camera);
    // Left while the browser was still asking.
    if (this.leaving) { this.takeCamera(null); audio?.stop(); return; }
    this.update({ micOn: this.snapshot.micOn && audio !== undefined, cameraOn: this.camera !== null, micTrouble: opened.mic, cameraTrouble: opened.camera });
    await this.connect(signalUrl, ticket);
    this.watchHealth(audio ?? null);
  }

  /** The peer connection's sections for my media and the slots, the signalling socket, the offer. */
  private async connect(signalUrl: string, ticket: string): Promise<void> {
    const media = this.media!;
    const audio = media.getAudioTracks()[0];
    // Sending even without a microphone, as the camera's section does: turning one on later needs no renegotiation (BUG-335).
    this.audioSender = this.pc.addTransceiver(audio ?? "audio", { direction: "sendrecv", streams: [media] }).sender;
    this.pc.addTransceiver("audio", { direction: "recvonly" });
    this.pc.addTransceiver("audio", { direction: "recvonly" });
    // Simulcast (RFC 8853): quarter, half and full size, smallest first; each tile receives the layer its size needs. The
    // camera section always sends, so turning the camera on in an audio call needs no renegotiation (T-135).
    const cameraTransceiver = this.pc.addTransceiver("video", {
      direction: "sendrecv", streams: [media],
      sendEncodings: [
        { rid: "q", scaleResolutionDownBy: 4, maxBitrate: capBitrate(150_000, this.bitRateCap) },
        { rid: "h", scaleResolutionDownBy: 2, maxBitrate: capBitrate(500_000, this.bitRateCap) },
        { rid: "f", maxBitrate: capBitrate(this.plan.cameraBitrate, this.bitRateCap) },
      ],
    });
    this.cameraSender = cameraTransceiver.sender;
    if (this.camera) await this.cameraSender.replaceTrack(this.camera);
    for (let i = 1; i < this.tiles; i++) this.pc.addTransceiver("video", { direction: "recvonly" });
    this.slotsOpened = true;
    // The shared screen: its own track (spec §6.5), sent only, empty until sharing starts (T-136).
    this.screenTransceiver = this.pc.addTransceiver("video", { direction: "sendonly" });
    this.secure();

    const ws = new WebSocket(`${signalUrl}?ticket=${encodeURIComponent(ticket)}`);
    this.ws = ws;
    ws.onmessage = (event) => void this.onSignal(JSON.parse(String(event.data)) as Record<string, unknown>);
    ws.onclose = (event) => {
      if (ws !== this.ws || this.snapshot.state === "closed") return;
      // The node ended it on purpose (removed, ended for everyone, my other device took over), or I left: closed for good.
      if (this.leaving || ["removed", "ended", "replaced", "restarting", "leftall"].includes(event.reason) || !this.renew) {
        this.update({ state: "closed", closedReason: event.reason || null });
        return;
      }
      void this.rejoin();
    };
    await new Promise<void>((resolve, reject) => { ws.onopen = () => resolve(); ws.onerror = () => reject(new Error("signal_unreachable")); });
    this.offering = false;
    this.offerAgain = false;
    await this.negotiate();
    this.sendState();
  }

  /** Waits between attempts to come back: soon at first, then less often; about two minutes in all. */
  static readonly RejoinDelays = [1000, 2000, 4000, 8000, 15000, 30000, 30000, 30000];

  /**
   * The signalling socket was lost (network down, node restarted): a new ticket, a new peer connection with the same
   * microphone and camera, the same call. The node lets the new connection replace the old one (spec §6.5). Gives up when
   * the API says the call is over or I was removed, or after the last attempt.
   */
  private async rejoin(): Promise<void> {
    if (this.reconnecting || this.leaving) return;
    this.reconnecting = true;
    this.update({ state: "reconnecting" });
    const handUp = this.snapshot.hands.includes(this.self);
    if (this.screen) await this.stopSharing().catch(() => undefined);
    try {
      for (const delay of CallConnection.RejoinDelays) {
        await new Promise((resolve) => setTimeout(resolve, delay));
        if (this.leaving) return;
        let fresh: { signalUrl: string; ticket: string };
        try {
          fresh = await this.renew!();
        } catch (failure) {
          const status = (failure as { status?: number }).status;
          if (status === 403 || status === 404 || status === 409) {
            // Removed, no longer allowed in, or the call ended meanwhile.
            this.update({ state: "closed", closedReason: status === 403 ? "removed" : "ended" });
            return;
          }
          continue; // the API is unreachable too: try again later
        }
        this.pc.close();
        this.pc = this.newPeer();
        this.slotsOpened = false;
        this.slotTracks.clear();
        this.videoSlots = [];
        try {
          await this.connect(fresh.signalUrl, fresh.ticket);
          if (handUp) this.setHand(true);
          return;
        } catch {
          // The node is not reachable yet.
        }
      }
      this.update({ state: "closed", closedReason: "lost" });
    } finally {
      this.reconnecting = false;
    }
  }

  private healthTimer: ReturnType<typeof setInterval> | null = null;
  private readonly qualityWindow = new QualityWindow();
  /** Receives my connection's quality summaries (every minute, and the rest when I leave) for the API (T-242). */
  onQuality: ((summary: QualitySummary) => void) | null = null;
  private levelTimer: ReturnType<typeof setInterval> | null = null;
  /** Who shows my microphone's level (T-333): told ten times a second, outside React's state so the call view does not redraw. */
  private readonly levelListeners = new Set<(level: number) => void>();
  private meter: { context: AudioContext; track: MediaStreamTrack } | null = null;

  /**
   * Every 2 s: my connection's quality from getStats (T-166). Every 100 ms: my microphone's level from a copy of its track
   * that stays live while I am muted, to tell me I am talking into a muted mic (T-167). Devices that stop are reported.
   */
  private watchHealth(mic: MediaStreamTrack | null): void {
    let totals: { received: number; lost: number } | null = null;
    this.healthTimer = setInterval(() => {
      void this.pc.getStats().then((report) => {
        const read = sampleOf(report, totals);
        totals = read.totals;
        const quality = qualityOf(read.sample);
        if (quality !== this.snapshot.quality) this.update({ quality });
        // The call quality report (T-242): a summary every minute.
        const summary = this.qualityWindow.feed(read.sample, streamOf(report), new Date());
        if (summary) this.onQuality?.(summary);
      }).catch(() => undefined);
    }, 2000);
    this.watchMic(mic);
  }

  /** My microphone's level and "talking while muted" (T-167), from a copy of its track; a new microphone track replaces the old meter. */
  private watchMic(mic: MediaStreamTrack | null): void {
    if (this.levelTimer) clearInterval(this.levelTimer);
    this.levelTimer = null;
    this.meter?.track.stop();
    void this.meter?.context.close().catch(() => undefined);
    this.meter = null;
    if (mic) mic.onended = () => this.update({ deviceProblem: "microphone" });
    if (!mic || typeof AudioContext === "undefined") return;
    const track = mic.clone();
    track.enabled = true;
    const context = new AudioContext();
    const analyser = context.createAnalyser();
    analyser.fftSize = 1024;
    context.createMediaStreamSource(new MediaStream([track])).connect(analyser);
    this.meter = { context, track };
    const samples = new Float32Array(analyser.fftSize);
    const detector = new MutedSpeechDetector();
    const handDetector = new MutedSpeechDetector(1500);
    this.levelTimer = setInterval(() => {
      analyser.getFloatTimeDomainData(samples);
      let sum = 0;
      for (const v of samples) sum += v * v;
      const rms = Math.sqrt(sum / samples.length);
      // Speech sits around 0.02–0.2 RMS: a square root spreads it over the meter. Nothing shows while muted.
      const level = this.snapshot.micOn ? Math.min(1, Math.sqrt(rms * 5)) : 0;
      this.levelListeners.forEach((listener) => listener(level));
      const talking = detector.feed(rms, !this.snapshot.micOn, performance.now());
      if (talking !== this.snapshot.talkingWhileMuted) this.update({ talkingWhileMuted: talking });
      const spoke = handDetector.feed(rms, this.snapshot.micOn && this.snapshot.hands.includes(this.self), performance.now());
      if (spoke && !this.snapshot.spokeWithHandUp) this.update({ spokeWithHandUp: true });
      else if (!this.snapshot.hands.includes(this.self) && this.snapshot.spokeWithHandUp) this.update({ spokeWithHandUp: false });
    }, 100);
  }

  /** My microphone's level, 0–1 (T-333 "mic volume indicator"); returns the unsubscribe. */
  onMicLevel(listener: (level: number) => void): () => void {
    this.levelListeners.add(listener);
    return () => { this.levelListeners.delete(listener); };
  }

  /** I am "me" in hands and states (the node's participant id). */
  get selfId(): string { return this.self; }

  /** Raise or lower my hand (T-154); organisers and presenters may lower someone else's. */
  setHand(up: boolean, participant?: string): void {
    this.send(participant ? { type: "hand", up, participant } : { type: "hand", up });
  }

  /** Organisers and presenters lower everyone's hand at once (T-377). */
  lowerHands(): void {
    this.send({ type: "lowerhands" });
  }

  /** A town hall's producer chooses how the audience sees shared content (T-502). */
  setStageLayout(layout: StageLayout | SpeakerLayout): void {
    this.send({ type: "stagelayout", layout });
  }

  /** A town hall's producer chooses who the audience sees, at most seven; null shows everyone on stage (T-334). */
  setOnScreen(participants: string[] | null): void {
    this.send({ type: "onscreen", participants });
  }

  /** An organiser or presenter puts someone in the spotlight for everyone, or takes them out (T-162, T-1024); I may take myself out (T-680). */
  setSpotlight(participant: string, on: boolean): void {
    this.send({ type: "spotlight", participant, on });
  }

  /** "Stop all spotlights" (T-1024). */
  stopSpotlights(): void {
    this.send({ type: "spotlight", participant: null });
  }

  private view: { screens: string[]; tiles: string[]; layers: number[] } | null = null;

  /** The tiles the layout shows (T-159–T-163): the node sends exactly these, each at the layer its size needs. */
  setView(view: { screens: string[]; tiles: string[]; layers: number[] }): void {
    const same = this.view && JSON.stringify(this.view) === JSON.stringify(view);
    this.view = view;
    if (!same) this.watch();
  }

  /** One of BlueChat's reactions, or a branded one by its key (T-341). */
  react(reaction: Reaction | string): void {
    this.send({ type: "react", reaction });
  }

  private reactionKey = 0;

  /** As the person sharing: let others mark my screen, or stop (which clears the marks, T-366). */
  annotate(on: boolean): void {
    this.send({ type: "annotate", on });
  }

  /** Turns real-time text on for everyone in the call (T-639); it stays on until everyone has left. */
  /** Writes in a town hall's attendee chat (T-647); the node sends it back to everyone, me included. */
  comment(text: string): boolean {
    const line = cleanComment(text);
    if (line) this.send({ type: "comment", text: line });
    return line !== null;
  }

  turnOnRtt(): void {
    this.send({ type: "rtt" });
  }

  private rttTimer: ReturnType<typeof setTimeout> | undefined;
  private rttSentAt: number | undefined;

  /** What I am typing in real-time text, whole, as I type; done: I stopped and it joins the feed. */
  typeRtt(text: string, done: boolean): void {
    const whole = text.slice(0, MAX_RTT_TEXT);
    // Letters typed fast after one another go together, the newest text always last (BUG-299).
    clearTimeout(this.rttTimer);
    const wait = (this.rttSentAt ?? 0) + RTT_GAP_MS - Date.now();
    if (!done && wait > 0 && wait <= RTT_GAP_MS) {
      this.rttTimer = setTimeout(() => this.typeRtt(whole, false), wait);
      return;
    }
    this.rttSentAt = Date.now();
    this.send({ type: "rtttext", text: whole, done });
    if (done && whole.trim()) this.update({ rttFeed: [...(this.snapshot.rttFeed ?? []), { participant: this.self, text: whole }] });
  }

  /** One stroke, sent in pieces of at most MAX_MARK_POINTS points that join up. */
  mark(id: string, color: number, points: number[]): void {
    const size = MAX_MARK_POINTS * 2;
    for (let start = 0, piece = 0; start < points.length - 1; start += size - 2, piece++) {
      this.send({ type: "mark", id: piece === 0 ? id : `${id}.${piece}`.slice(0, 32), color, points: points.slice(start, start + size) });
      if (start + size >= points.length) break;
    }
  }

  /** The laser pointer (T-789): where it points on the shared screen, or null to put it away. Not kept by the node. */
  point(at: [number, number] | null, color = 0): void {
    this.send({ type: "pointer", points: at ?? [], color });
  }

  /** As the person sharing (or an organiser): wipe the marks. */
  clearMarks(): void {
    this.send({ type: "clearmarks" });
  }

  /** My own shared screen, to see the marks others put on it. */
  get localScreen(): MediaStreamTrack | null { return this.screen; }

  /** The connection's statistics now, for "Call health" (T-699). */
  stats(): Promise<RTCStatsReport> { return this.pc.getStats(); }

  private sendState(): void {
    this.send({ type: "state", mic: this.snapshot.micOn, camera: this.snapshot.cameraOn,
      beside: this.snapshot.sharingScreen && this.snapshot.besideContent === true,
      ...(this.snapshot.besideSide ? { side: this.snapshot.besideSide } : {}), ...(this.snapshot.besideSize ? { size: this.snapshot.besideSize } : {}) });
  }

  get localStream(): MediaStream | null { return this.media; }

  /** Speech keeps Opus near its usual rate; music mode (T-499, T-500) lifts the cap up to what the answer allows. */
  private async capAudio(): Promise<void> {
    if (!this.audioSender) return;
    const parameters = this.audioSender.getParameters();
    if (!parameters.encodings?.length) return;
    parameters.encodings[0]!.maxBitrate = capBitrate(readDevicePrefs().musicMode ? undefined : SPEECH_BITRATE, this.bitRateCap);
    await this.audioSender.setParameters(parameters).catch((e: unknown) => console.warn("audio bitrate cap failed", e));
  }

  /**
   * High-fidelity music mode during the call (T-500; Microsoft Support, read 2026-12-14: Mic › "More audio settings" › "High fidelity music
   * mode"): the microphone opens again with or without the speech filters and the bitrate cap follows. Muted stays muted.
   */
  async setMusicMode(on: boolean): Promise<void> {
    if (!await this.reopenMicrophone({ musicMode: on }, { musicMode: !on })) on = !on;
    this.update({ musicMode: on });
    await this.capAudio();
  }

  /**
   * Noise suppression during the call (T-990; Microsoft Support "Reduce background noise in Microsoft Teams meetings", read 2026-12-26:
   * it can be changed in a meeting's audio settings). Kept as the choice on this device, as in Settings > Devices.
   */
  async setNoiseSuppression(on: boolean): Promise<void> {
    await this.reopenMicrophone({ noiseSuppression: on }, { noiseSuppression: !on });
    this.update({});
  }

  /** Opens my microphone again with a changed choice; when that fails, as it was, and says so with false. */
  private async reopenMicrophone(change: Partial<DevicePrefs>, back: Partial<DevicePrefs>): Promise<boolean> {
    const prefs = saveDevicePrefs(change);
    const old = this.media?.getAudioTracks()[0];
    if (!this.media || !old || !this.audioSender || this.screenSound) return true; // for the next time it opens
    const device = old.getSettings().deviceId ?? prefs.microphone;
    const enabled = old.enabled;
    // The old capture (and its meter copy) closes first: Chrome opens a device already in use with the processing it already has
    // (echo cancellation came back off with music mode while the speech track was still open).
    this.watchMic(null);
    old.stop();
    let track: MediaStreamTrack;
    let changed = true;
    try {
      track = (await navigator.mediaDevices.getUserMedia({ audio: micConstraints(prefs, device) })).getAudioTracks()[0]!;
    } catch (failure) {
      const previous = saveDevicePrefs(back);
      track = (await navigator.mediaDevices.getUserMedia({ audio: micConstraints(previous, device) })).getAudioTracks()[0]!;
      changed = false;
      console.warn("microphone with the changed settings failed", failure);
    }
    track.enabled = enabled;
    await this.audioSender.replaceTrack(track);
    this.media.removeTrack(old);
    this.media.addTrack(track);
    this.watchMic(track);
    return changed;
  }

  /**
   * Another microphone during the call (T-678; Microsoft Support "Use meeting controls in Microsoft Teams", read 2026-12-15: "Select the
   * dropdown arrow next to Mic to adjust your sound settings"): kept as the choice, and the capture opens again on it. Muted stays muted.
   * While my screen's sound is mixed in, the choice waits for the next call.
   */
  async useMicrophone(deviceId: string): Promise<void> {
    const prefs = saveDevicePrefs({ microphone: deviceId });
    const old = this.media?.getAudioTracks()[0];
    if (!this.media || !old || !this.audioSender || this.screenSound) return;
    const enabled = old.enabled;
    this.watchMic(null);
    old.stop();
    let track: MediaStreamTrack;
    try {
      track = (await navigator.mediaDevices.getUserMedia({ audio: micConstraints(prefs, deviceId) })).getAudioTracks()[0]!;
    } catch (failure) {
      // That device could not be opened: the system's default keeps me heard.
      console.warn("microphone change failed", failure);
      track = (await navigator.mediaDevices.getUserMedia({ audio: micConstraints(prefs, "") })).getAudioTracks()[0]!;
    }
    track.enabled = enabled;
    await this.audioSender.replaceTrack(track);
    this.media.removeTrack(old);
    this.media.addTrack(track);
    this.watchMic(track);
    this.update({});
  }

  /** Another camera during the call (T-678, the dropdown next to Camera): kept as the choice; an open camera switches to it. */
  async useCamera(deviceId: string): Promise<void> {
    saveDevicePrefs({ camera: deviceId });
    if (!this.openedCamera) return;
    const stream = await navigator.mediaDevices.getUserMedia({ video: { ...this.plan.camera, ...(deviceId ? { deviceId: { exact: deviceId } } : {}) } });
    const track = stream.getVideoTracks()[0];
    if (!track) return;
    // Turned off while the other one was opening.
    if (!this.openedCamera) { track.stop(); return; }
    this.takeCamera(track);
    await this.cameraSender?.replaceTrack(this.camera);
    this.update({});
  }

  /** Brighten or soften my camera from now on (T-989): kept as the choice; nothing is renegotiated. */
  async setTouch(touch: Touch): Promise<void> {
    saveDevicePrefs({ brighten: touch.brighten, soften: touch.soften });
    if (this.touch && (touch.brighten || touch.soften)) { this.touch.set(touch); return; }
    if (!this.openedCamera) return;
    this.takeCamera(this.openedCamera);
    await this.cameraSender?.replaceTrack(this.camera);
    this.update({});
  }

  /** Makes this my camera (null for none), touched up as I chose; the one before is closed. The sender is the caller's to tell. */
  private takeCamera(track: MediaStreamTrack | null, touch: Touch = touchPrefs()): void {
    const [sent, opened, before] = [this.camera, this.openedCamera, this.touch];
    this.openedCamera = track;
    this.touch = track && touchUp(track, touch, () => {
      // The browser could not do it after all: the camera goes out as it is.
      if (this.openedCamera !== track) return;
      this.takeCamera(track, { brighten: false, soften: false });
      void this.cameraSender?.replaceTrack(this.camera).catch(() => undefined);
      this.update({});
    });
    this.camera = this.touch?.track ?? track;
    if (track) track.onended = () => this.update({ deviceProblem: "camera" });
    for (const old of [sent, track]) if (old && old !== this.camera) this.media?.removeTrack(old);
    if (this.camera && !this.media?.getTracks().includes(this.camera)) this.media?.addTrack(this.camera);
    before?.stop();
    if (opened !== track) opened?.stop();
  }

  setMic(on: boolean): void {
    this.micWanted = on;
    // None yet, or it stopped (unplugged): opened now, and on once it is (BUG-335).
    if (on && this.media && !this.media.getAudioTracks().some((track) => track.readyState !== "ended")) {
      void this.openMicrophone();
      return;
    }
    this.media?.getAudioTracks().forEach((track) => { track.enabled = on; });
    // Muted by someone else: the node forwards my microphone again only once I say so.
    if (on && this.snapshot.mutedByOthers) this.send({ type: "unmute" });
    this.update({ micOn: on, mutedByOthers: on ? false : this.snapshot.mutedByOthers });
    this.sendState();
  }

  private micWanted = true;
  private openingMic = false;

  private async openMicrophone(): Promise<void> {
    if (this.openingMic) return;
    this.openingMic = true;
    try {
      const track = (await navigator.mediaDevices.getUserMedia({ audio: micConstraints(readDevicePrefs()) })).getAudioTracks()[0]!;
      if (this.leaving || !this.media) { track.stop(); return; }
      for (const old of [...this.media.getAudioTracks()]) this.media.removeTrack(old);
      this.media.addTrack(track);
      // With my screen's sound going out, the microphone joins it in the mix.
      if (this.screenSound) await this.mixScreenSound(this.screenSound.system);
      else await this.audioSender?.replaceTrack(track);
      this.watchMic(track);
      await this.capAudio();
      this.update({ micTrouble: null, deviceProblem: this.snapshot.deviceProblem === "microphone" ? null : this.snapshot.deviceProblem });
      this.setMic(this.micWanted);
    } catch (failure) {
      this.update({ micOn: false, micTrouble: troubleOf(failure) });
    } finally {
      this.openingMic = false;
    }
  }

  /** Closes the notice about a microphone or camera that did not open. */
  dismissTrouble(): void { this.update({ micTrouble: null, cameraTrouble: null }); }

  /** Camera on or off at any time in the call (T-135): off stops sending (the others see the name), on opens it again. */
  async setCamera(on: boolean): Promise<void> {
    if (on && !this.openedCamera) {
      // The camera chosen in the dropdown (T-678) or before joining.
      const camera = readDevicePrefs().camera;
      try {
        const stream = await navigator.mediaDevices.getUserMedia({ video: { ...this.plan.camera, ...(camera ? { deviceId: { ideal: camera } } : {}) } });
        if (this.leaving) { stream.getTracks().forEach((track) => track.stop()); return; }
        this.takeCamera(stream.getVideoTracks()[0] ?? null);
      } catch (failure) {
        this.update({ cameraTrouble: troubleOf(failure) });
        return;
      }
      this.update({ cameraTrouble: null, deviceProblem: this.snapshot.deviceProblem === "camera" ? null : this.snapshot.deviceProblem });
    }
    if (!on) this.takeCamera(null);
    await this.cameraSender?.replaceTrack(this.camera);
    this.update({ cameraOn: this.camera !== null });
    this.sendState();
  }

  /**
   * Shares a screen or window (T-136), sharp rather than smooth ("detail"); ends when the browser's own "stop" is used.
   * When the person lets the browser share the sound too, it goes out mixed with their microphone on the same audio track
   * (no new stream for the node to route); muting then silences only the microphone.
   * A screen already chosen (sharing from a chat starts the call after the choice, T-477) is passed in.
   */
  async shareScreen(chosen?: MediaStream): Promise<void> {
    if (this.screen || !this.screenTransceiver) {
      chosen?.getTracks().forEach((track) => track.stop());
      return;
    }
    const height = this.plan.screenHeight;
    const stream = chosen ?? await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: { ideal: 15 }, ...(height ? { height: { max: height } } : {}) },
      audio: true });
    const track = stream.getVideoTracks()[0];
    if (!track) return;
    if (chosen && height) await track.applyConstraints({ height: { max: height } }).catch(() => undefined);
    track.contentHint = "detail";
    track.onended = () => void this.stopSharing();
    this.screen = track;
    await this.screenTransceiver.sender.replaceTrack(track);
    const screenRate = capBitrate(this.plan.screenBitrate ?? undefined, this.bitRateCap);
    if (screenRate) {
      const parameters = this.screenTransceiver.sender.getParameters();
      if (parameters.encodings?.[0]) {
        parameters.encodings[0].maxBitrate = screenRate;
        await this.screenTransceiver.sender.setParameters(parameters).catch(() => undefined);
      }
    }
    const system = stream.getAudioTracks()[0];
    if (system && this.audioSender && typeof AudioContext !== "undefined") {
      await this.mixScreenSound(system);
    } else {
      system?.stop();
    }
    this.send({ type: "share", on: true });
    this.update({ shareTakenBy: null, sharingScreen: true, sharingSound: this.screenSound !== null, canShareSound: this.screenSound !== null });
  }

  /** My screen's sound goes out on my microphone's track, with my voice when I have a microphone (BUG-335). */
  private async mixScreenSound(system: MediaStreamTrack): Promise<void> {
    const before = this.screenSound?.mix;
    const mix = mixAudio([...(this.media?.getAudioTracks() ?? []), system], AudioContext);
    this.screenSound = { system, mix };
    await this.audioSender?.replaceTrack(mix.track);
    before?.close();
  }

  /**
   * Shares a video playing in the page on stage (T-821; Microsoft Support "Manage what attendees see in Microsoft Teams": "share a video
   * from OneDrive directly on the event stage … without relying on traditional screen sharing"). The element's picture and sound go out
   * as the shared content, smooth rather than sharp; its own controls play, pause and seek it for everyone.
   */
  async shareVideo(video: HTMLVideoElement): Promise<void> {
    const capture = (video as HTMLVideoElement & { captureStream?: () => MediaStream; mozCaptureStream?: () => MediaStream });
    const stream = capture.captureStream?.() ?? capture.mozCaptureStream?.();
    if (!stream) throw new Error("video_capture_unsupported");
    await this.shareScreen(stream);
    if (this.screen) this.screen.contentHint = "motion";
    this.update({ sharingVideo: true });
  }

  /**
   * Turns the shared screen's sound off or back on while sharing (T-734; Microsoft Support "Share sound from your computer in
   * Microsoft Teams meetings or live events", read 2026-12-16: during a share, "Include sound" turns it on or off). The sound
   * stays in the mix; switched off it is silence, so nothing is renegotiated. Without sound from the browser there is nothing to turn on.
   */
  setShareSound(on: boolean): void {
    if (!this.screenSound) return;
    this.screenSound.system.enabled = on;
    this.update({ sharingSound: on });
  }

  /**
   * Pause the share (T-851; Microsoft 365 Roadmap 582049: "Presenters can now pause their screen share during a Teams meeting, update
   * their content privately, and resume when they're ready."; "Attendees see the last frame"). The last frame is drawn once and sent as a
   * still picture in place of the screen, so nothing is renegotiated; resuming puts the screen back.
   */
  async pauseSharing(on: boolean): Promise<void> {
    const sender = this.screenTransceiver?.sender;
    if (!this.screen || !sender || on === (this.snapshot.sharePaused === true)) return;
    if (!on) {
      await sender.replaceTrack(this.screen);
      this.stopStill();
      this.update({ sharePaused: false });
      return;
    }
    const settings = this.screen.getSettings();
    const canvas = document.createElement("canvas");
    canvas.width = settings.width ?? 1280;
    canvas.height = settings.height ?? 720;
    const context = canvas.getContext("2d");
    const capture = (canvas as HTMLCanvasElement & { captureStream?: (rate?: number) => MediaStream }).captureStream;
    if (!context || !capture) return;
    const video = document.createElement("video");
    video.muted = true;
    video.srcObject = new MediaStream([this.screen]);
    await video.play().catch(() => undefined);
    context.drawImage(video, 0, 0, canvas.width, canvas.height);
    video.srcObject = null;
    const still = capture.call(canvas, 1).getVideoTracks()[0];
    if (!still) return;
    still.contentHint = "detail";
    // A still canvas only sends a frame when it is drawn: redraw it now and then so late joiners and lost packets catch up.
    const redraw = window.setInterval(() => context.drawImage(canvas, 0, 0), 1000);
    this.still = { track: still, redraw };
    await sender.replaceTrack(still);
    this.update({ sharePaused: true });
  }

  private still: { track: MediaStreamTrack; redraw: number } | null = null;

  private stopStill(): void {
    if (!this.still) return;
    window.clearInterval(this.still.redraw);
    this.still.track.stop();
    this.still = null;
  }

  /** Hold (T-137): the node stops my media both ways until I resume. */
  setHold(on: boolean): void {
    this.send({ type: "hold", on });
    this.update({ onHold: on });
  }

  dismissShareTaken(): void { this.update({ shareTakenBy: null }); }

  async stopSharing(): Promise<void> {
    this.stopStill();
    this.screen?.stop();
    this.screen = null;
    await this.screenTransceiver?.sender.replaceTrack(null);
    if (this.screenSound) {
      this.screenSound.system.stop();
      this.screenSound.mix.close();
      this.screenSound = null;
      await this.audioSender?.replaceTrack(this.media?.getAudioTracks()[0] ?? null);
    }
    if (this.snapshot.sharingScreen) this.send({ type: "share", on: false });
    const wasBeside = this.snapshot.besideContent === true;
    this.update({ sharingScreen: false, sharingSound: false, canShareSound: false, besideContent: false, sharingVideo: false, sharePaused: false });
    if (wasBeside) this.sendState();
  }

  /**
   * While sharing, show my video beside my content for everyone (T-503; Microsoft Support "Present content in Microsoft Teams meetings",
   * read 2026-12-14: Layout "Side-by-side", chosen "while your camera is turned on and you're sharing content").
   */
  setBesideContent(on: boolean): void {
    this.update({ besideContent: on });
    this.sendState();
  }

  /**
   * Where my video sits beside my content and how wide (T-717; Microsoft Support "Presenter modes in Microsoft Teams", read 2026-12-16:
   * "In Position, select where you want your video to appear relative to the shared content."; "Move the Size slider…";
   * "Your audience will see your changes in real time.").
   */
  setBesideLayout(side: BesideSide, size: number): void {
    this.update({ besideSide: side, besideSize: Math.min(BESIDE_MAX, Math.max(BESIDE_MIN, Math.round(size))) });
    this.sendState();
  }

  /**
   * "Leave on all my devices" (T-718; Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16: "Ensure your
   * privacy by leaving your meeting from all the devices you joined on with one tap."): the node closes my other devices too.
   */
  leaveEverywhere(): void {
    this.send({ type: "leaveall" });
    this.leave();
  }

  leave(): void {
    this.leaving = true;
    this.e2eeWorker?.terminate();
    if (this.healthTimer) clearInterval(this.healthTimer);
    const rest = this.qualityWindow.flush(new Date());
    if (rest) this.onQuality?.(rest);
    if (this.levelTimer) clearInterval(this.levelTimer);
    this.meter?.track.stop();
    void this.meter?.context.close().catch(() => undefined);
    this.meter = null;
    this.ws?.close();
    this.pc.close();
    this.takeCamera(null);
    this.media?.getTracks().forEach((track) => track.stop());
    this.screen?.stop();
    this.screenSound?.system.stop();
    this.screenSound?.mix.close();
    this.update({ state: "closed" });
  }

  private send(message: Record<string, unknown>): void {
    if (this.ws?.readyState === WebSocket.OPEN) this.ws.send(JSON.stringify({ v: 1, ...message }));
  }

  private async onSignal(message: Record<string, unknown>): Promise<void> {
    switch (message.type) {
      case "answer":
        if (this.pc.signalingState === "stable") break; // its offer was taken back meanwhile
        // Music mode (T-499): my Opus encoder may use the music bitrate and stereo.
        // Opus may go up to the music rate (T-499); speech is capped near its usual rate on the sender (T-500), so music mode can come and go.
        await this.pc.setRemoteDescription({ type: "answer", sdp: withMusicBitrate(String(message.sdp)) });
        await this.capAudio();
        this.mapTracks();
        await this.negotiated();
        break;
      case "roster": {
        // Names the meeting hides come empty (T-507); the call's view shows those as "Attendee".
        const participants = (message.participants as CallParticipant[]).filter((p) => p.id !== this.self);
        this.update({ participants });
        this.watch();
        break;
      }
      case "slots":
        this.videoSlots = (message.video as SlotInfo[]) ?? [];
        this.audioSlots = (message.audio as SlotInfo[]) ?? [];
        this.mapTracks();
        break;
      case "layers":
        if (this.cameraSender && Array.isArray(message.active)) void applyActiveLayers(this.cameraSender, message.active as boolean[]);
        break;
      case "held":
        this.update({ held: (message.participants as string[]).filter((id) => id !== this.self) });
        break;
      case "screens":
        this.update({ sharing: (message.participants as string[]).filter((id) => id !== this.self) });
        this.watch();
        break;
      case "stopshare":
        // Someone else shares now and the meeting shows no more screens at once (T-959).
        if (this.screen) {
          await this.stopSharing();
          this.update({ shareTakenBy: String(message.by) });
        }
        break;
      case "speaker":
        this.update({ speaker: String(message.participant) });
        break;
      case "onscreen":
        this.update({ onScreen: Array.isArray(message.participants) ? message.participants.filter((x): x is string => typeof x === "string") : null });
        break;
      case "stagelayout":
        if (STAGE_LAYOUTS.includes(message.layout as StageLayout)) {
          this.update({ stageLayout: message.layout as StageLayout, stageLayoutBy: typeof message.by === "string" && message.by ? message.by : null });
        } else if (SPEAKER_LAYOUTS.includes(message.layout as SpeakerLayout)) {
          this.update({ speakerLayout: message.layout as SpeakerLayout, speakerLayoutBy: typeof message.by === "string" && message.by ? message.by : null });
        }
        break;
      case "spotlight":
        this.update({ spotlights: Array.isArray(message.participants) ? message.participants.filter((id): id is string => typeof id === "string") : [] });
        break;
      case "recording":
        this.update({ recording: message.on === true });
        break;
      case "caption":
        if (typeof message.text === "string" && typeof message.sequence === "number") {
          for (const listener of this.captionListeners) listener(message.sequence, message.text);
        }
        break;
      case "rtt":
        this.update({ rtt: message.on === true });
        break;
      case "comment": {
        const comment = commentOf(message);
        if (!comment) break;
        const kept = (this.snapshot.comments ?? []).filter((item) => item.id !== comment.id);
        this.update({ comments: [...kept, comment].sort((a, b) => a.id - b.id).slice(-MAX_COMMENTS) });
        break;
      }
      case "comments":
        if (Array.isArray(message.comments)) {
          this.update({ comments: message.comments.map(commentOf).filter((item): item is CommentLine => item !== null).slice(-MAX_COMMENTS) });
        }
        break;
      case "rtttext": {
        const who = typeof message.participant === "string" ? message.participant : null;
        if (!who || who === this.self || typeof message.text !== "string") break;
        const drafts = { ...(this.snapshot.rttDrafts ?? {}) };
        delete drafts[who];
        if (message.done === true) {
          if (message.text.trim()) this.update({ rttDrafts: drafts, rttFeed: [...(this.snapshot.rttFeed ?? []), { participant: who, text: message.text }] });
          else this.update({ rttDrafts: drafts });
        } else {
          this.update({ rttDrafts: message.text ? { ...drafts, [who]: message.text } : drafts });
        }
        break;
      }
      case "annotation":
        this.update({ annotation: typeof message.participant === "string" ? message.participant : null });
        break;
      case "mark":
        this.update({ marks: [...this.snapshot.marks, { participant: String(message.participant), id: String(message.id), color: Number(message.color),
          points: (message.points as number[]) ?? [] }].slice(-500) });
        break;
      case "pointer": {
        const lasers = { ...(this.snapshot.lasers ?? {}) };
        const who = String(message.participant);
        if (typeof message.x === "number" && typeof message.y === "number") lasers[who] = { x: message.x, y: message.y, color: Number(message.color ?? 0) };
        else delete lasers[who];
        this.update({ lasers });
        break;
      }
      case "marks":
        this.update({ marks: ((message.marks as ScreenMark[]) ?? []).map((item) => ({ participant: String(item.participant), id: String(item.id),
          color: Number(item.color), points: item.points ?? [] })) });
        break;
      case "hands":
        this.update({ hands: (message.participants as string[]) ?? [] });
        break;
      case "reaction": {
        const flying = { key: ++this.reactionKey, participant: String(message.participant), reaction: String(message.reaction) };
        this.update({ reactions: [...this.snapshot.reactions, flying].slice(-30) });
        setTimeout(() => this.update({ reactions: this.snapshot.reactions.filter((r) => r.key !== flying.key) }), REACTION_MS);
        break;
      }
      case "states": {
        const states: CallSnapshot["states"] = {};
        for (const s of (message.participants as { id: string; mic: boolean; camera: boolean; beside?: boolean; side?: string; size?: number }[]) ?? [])
          states[s.id] = s.beside === true ? { mic: s.mic, camera: s.camera, beside: true,
            ...(s.side === "left" || s.side === "right" ? { side: s.side } : {}), ...(typeof s.size === "number" ? { size: s.size } : {}) }
            : { mic: s.mic, camera: s.camera };
        this.update({ states });
        break;
      }
      case "muted":
        this.setMic(false);
        this.update({ mutedByOthers: true });
        break;
      case "permissions": {
        // Rights taken away during the meeting stop here too, not only on the node.
        const permissions = Number(message.permissions);
        this.update({ permissions });
        if ((permissions & 1) === 0 && this.snapshot.micOn) this.setMic(false);
        if ((permissions & 2) === 0 && this.snapshot.cameraOn) await this.setCamera(false).catch(() => undefined);
        if ((permissions & 4) === 0 && this.snapshot.sharingScreen) await this.stopSharing().catch(() => undefined);
        break;
      }
      case "error":
        // An offer the node refused leaves no answer coming: take it back so the next one can go (T-375).
        if (this.pc.signalingState === "have-local-offer") {
          await this.pc.setLocalDescription({ type: "rollback" }).catch(() => undefined);
          this.dropRefusedSlots();
          await this.negotiated().catch((e: unknown) => console.warn("offer failed", e));
        }
        this.update({ error: String(message.code) });
        break;
    }
  }

  /**
   * What the tiles show: someone's shared screen first (full layer), then the others in roster order (pagination comes with
   * the meeting layouts, Phase 7), each at the layer its size needs.
   */
  private watch(): void {
    if (this.view) {
      // The layout's choice, minus anyone who left since.
      const here = new Set(this.snapshot.participants.map((p) => p.id));
      const screen = this.view.screens.filter((id) => this.snapshot.sharing.includes(id)).map((id) => `screen:${id}`);
      const offset = this.view.screens.length;
      const tiles = this.view.tiles.map((id, i) => ({ id, layer: this.view!.layers[i + offset] ?? 1 })).filter((tile) => here.has(tile.id));
      this.send({ type: "watch", participants: [...screen, ...tiles.map((tile) => tile.id)].slice(0, this.tiles),
        layers: [...screen.map(() => 2), ...tiles.map((tile) => tile.layer)].slice(0, this.tiles) });
      return;
    }
    const screens = this.snapshot.sharing.slice(0, 2).map((id) => `screen:${id}`);
    const people = this.snapshot.participants.map((p) => p.id).slice(0, Math.max(0, this.tiles - screens.length));
    const layer = layerFor(people.length + 4 * screens.length);
    this.send({ type: "watch", participants: [...screens, ...people], layers: [...screens.map(() => 2), ...people.map(() => layer)] });
  }

  /** Remote tracks by slot ssrc (from the answer), then participant → track from the node's slot list. */
  private mapTracks(): void {
    const sdp = this.pc.remoteDescription?.sdp;
    if (!sdp) return;
    const ssrcs = slotSsrcsByMid(sdp);
    for (const transceiver of this.pc.getTransceivers()) {
      const ssrc = transceiver.mid ? ssrcs.get(transceiver.mid) : undefined;
      if (ssrc !== undefined) this.slotTracks.set(ssrc, transceiver.receiver.track);
    }
    const audio = this.pc.getTransceivers().filter((t) => t.receiver.track.kind === "audio").map((t) => t.receiver.track);
    const video = new Map<string, MediaStreamTrack>();
    for (const slot of this.videoSlots) {
      const track = this.slotTracks.get(slot.ssrc);
      if (slot.participant && track) video.set(slot.participant, track);
    }
    const audioOwners = new Map<string, string>();
    for (const slot of this.audioSlots) {
      const track = this.slotTracks.get(slot.ssrc);
      if (slot.participant && track) audioOwners.set(track.id, slot.participant);
    }
    this.update({ video, audio, audioOwners });
  }

  private update(change: Partial<CallSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...change };
    this.listeners.forEach((listener) => listener(this.snapshot));
  }
}

/** Several audio tracks mixed into one (WebAudio); the sources keep their own `enabled`, so a muted mic stays silent. */
export interface AudioMix {
  track: MediaStreamTrack;
  close(): void;
}

export function mixAudio(tracks: MediaStreamTrack[], AudioContextClass: typeof AudioContext): AudioMix {
  const context = new AudioContextClass();
  const destination = context.createMediaStreamDestination();
  for (const track of tracks) context.createMediaStreamSource(new MediaStream([track])).connect(destination);
  const track = destination.stream.getAudioTracks()[0]!;
  return { track, close: () => { track.stop(); void context.close().catch(() => undefined); } };
}

/**
 * The node's word on which simulcast layers anyone watches (spec §6.5, smallest first, as the encodings are): the browser
 * stops encoding the others and its uplink carries only what is used. Unchanged layers are not touched.
 */
export async function applyActiveLayers(sender: RTCRtpSender, active: boolean[]): Promise<void> {
  const parameters = sender.getParameters();
  let changed = false;
  parameters.encodings.forEach((encoding, index) => {
    const on = index < active.length ? active[index] !== false : true;
    if (encoding.active !== on) {
      encoding.active = on;
      changed = true;
    }
  });
  if (changed) await sender.setParameters(parameters).catch(() => undefined);
}
