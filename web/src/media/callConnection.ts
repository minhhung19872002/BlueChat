// @bluechat/media-client (spec §6.8, docs/00 D33): one RTCPeerConnection to the media node. My microphone and camera go
// up on the first audio and video sections; every section brings one "slot" down (three audio slots for the loudest
// others, one video slot per visible tile). The node says which participant each slot carries; tiles follow that.

export interface CallParticipant { id: string; name: string }

export interface CallSnapshot {
  state: "connecting" | "connected" | "reconnecting" | "closed";
  participants: CallParticipant[];
  /** Video slot track per participant shown, by participant id. */
  video: Map<string, MediaStreamTrack>;
  /** The three audio slots' tracks: all of them play (the node fills them with the loudest others). */
  audio: MediaStreamTrack[];
  speaker: string | null;
  micOn: boolean;
  cameraOn: boolean;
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
  private readonly pc: RTCPeerConnection;
  private ws: WebSocket | null = null;
  private media: MediaStream | null = null;
  private listeners = new Set<(s: CallSnapshot) => void>();
  private slotTracks = new Map<number, MediaStreamTrack>(); // slot ssrc → remote track
  private videoSlots: SlotInfo[] = [];
  private snapshot: CallSnapshot;

  constructor(private readonly self: string, private readonly tiles: number, video: boolean) {
    this.pc = new RTCPeerConnection({ bundlePolicy: "max-bundle", rtcpMuxPolicy: "require" });
    this.snapshot = { state: "connecting", participants: [], video: new Map(), audio: [], speaker: null, micOn: true, cameraOn: video, error: null };
    this.pc.onconnectionstatechange = () => {
      const s = this.pc.connectionState;
      if (s === "connected") this.update({ state: "connected" });
      else if (s === "disconnected" || s === "failed") this.update({ state: "reconnecting" });
    };
    this.pc.ontrack = () => this.mapTracks();
  }

  subscribe(listener: (s: CallSnapshot) => void): () => void {
    this.listeners.add(listener);
    listener(this.snapshot);
    return () => this.listeners.delete(listener);
  }

  /** Opens the camera/microphone and joins through the node's signalling WebSocket. */
  async join(signalUrl: string, ticket: string, media?: MediaStream): Promise<void> {
    // Echo cancellation, noise suppression and gain control are the browser's (spec §6.8).
    this.media = media ?? await navigator.mediaDevices.getUserMedia({
      audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true },
      video: this.snapshot.cameraOn ? { width: { ideal: 1280 }, height: { ideal: 720 } } : false,
    });
    const audio = this.media.getAudioTracks()[0];
    const camera = this.media.getVideoTracks()[0];
    this.pc.addTransceiver(audio ?? "audio", { direction: audio ? "sendrecv" : "recvonly", streams: [this.media] });
    this.pc.addTransceiver("audio", { direction: "recvonly" });
    this.pc.addTransceiver("audio", { direction: "recvonly" });
    // Simulcast (RFC 8853): quarter, half and full size, smallest first; each tile receives the layer its size needs.
    this.pc.addTransceiver(camera ?? "video", {
      direction: camera ? "sendrecv" : "recvonly", streams: [this.media],
      sendEncodings: camera ? [
        { rid: "q", scaleResolutionDownBy: 4, maxBitrate: 150_000 },
        { rid: "h", scaleResolutionDownBy: 2, maxBitrate: 500_000 },
        { rid: "f", maxBitrate: 1_200_000 },
      ] : undefined,
    });
    for (let i = 1; i < this.tiles; i++) this.pc.addTransceiver("video", { direction: "recvonly" });

    const ws = new WebSocket(`${signalUrl}?ticket=${encodeURIComponent(ticket)}`);
    this.ws = ws;
    ws.onmessage = (event) => void this.onSignal(JSON.parse(String(event.data)) as Record<string, unknown>);
    ws.onclose = () => { if (this.snapshot.state !== "closed") this.update({ state: "closed" }); };
    await new Promise<void>((resolve, reject) => { ws.onopen = () => resolve(); ws.onerror = () => reject(new Error("signal_unreachable")); });
    await this.pc.setLocalDescription(await this.pc.createOffer());
    this.send({ type: "offer", sdp: this.pc.localDescription?.sdp });
  }

  get localStream(): MediaStream | null { return this.media; }

  setMic(on: boolean): void {
    this.media?.getAudioTracks().forEach((track) => { track.enabled = on; });
    this.update({ micOn: on });
  }

  setCamera(on: boolean): void {
    this.media?.getVideoTracks().forEach((track) => { track.enabled = on; });
    this.update({ cameraOn: on });
  }

  leave(): void {
    this.ws?.close();
    this.pc.close();
    this.media?.getTracks().forEach((track) => track.stop());
    this.update({ state: "closed" });
  }

  private send(message: Record<string, unknown>): void {
    if (this.ws?.readyState === WebSocket.OPEN) this.ws.send(JSON.stringify({ v: 1, ...message }));
  }

  private async onSignal(message: Record<string, unknown>): Promise<void> {
    switch (message.type) {
      case "answer":
        await this.pc.setRemoteDescription({ type: "answer", sdp: String(message.sdp) });
        this.mapTracks();
        break;
      case "roster": {
        const participants = (message.participants as CallParticipant[]).filter((p) => p.id !== this.self);
        this.update({ participants });
        // The first tiles show the others in roster order (pagination comes with the meeting layouts, Phase 7).
        const shown = participants.slice(0, this.tiles).map((p) => p.id);
        this.send({ type: "watch", participants: shown, layers: shown.map(() => layerFor(shown.length)) });
        break;
      }
      case "slots":
        this.videoSlots = (message.video as SlotInfo[]) ?? [];
        this.mapTracks();
        break;
      case "speaker":
        this.update({ speaker: String(message.participant) });
        break;
      case "error":
        this.update({ error: String(message.code) });
        break;
    }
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
    this.update({ video, audio });
  }

  private update(change: Partial<CallSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...change };
    this.listeners.forEach((listener) => listener(this.snapshot));
  }
}
