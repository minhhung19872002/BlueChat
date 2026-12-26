import { afterEach, describe, expect, it, vi } from "vitest";
import { CallConnection, type CallSnapshot } from "./callConnection";
import { readDevicePrefs } from "./devicePrefs";

const track = (kind: "audio" | "video", id = kind) => ({ kind, id, enabled: true, readyState: "live", stop: vi.fn(), onended: null }) as unknown as MediaStreamTrack;
class FakeStream {
  private readonly tracks: MediaStreamTrack[];
  constructor(tracks: MediaStreamTrack[] = []) { this.tracks = [...tracks]; }
  getTracks() { return this.tracks; }
  getAudioTracks() { return this.tracks.filter((t) => t.kind === "audio"); }
  getVideoTracks() { return this.tracks.filter((t) => t.kind === "video"); }
  addTrack(t: MediaStreamTrack) { this.tracks.push(t); }
  removeTrack(t: MediaStreamTrack) { this.tracks.splice(this.tracks.indexOf(t), 1); }
}
const failure = (name: string) => Object.assign(new Error(name), { name });

/** The browser's devices: what each asks for, answered by a track or a failure's name. */
function devices(answers: { audio: string | null; video: string | null }) {
  const getUserMedia = vi.fn((asked: MediaStreamConstraints) => {
    const wrong = (asked.audio && answers.audio) || (asked.video && answers.video);
    if (wrong) return Promise.reject(failure(wrong));
    return Promise.resolve(new FakeStream([...(asked.audio ? [track("audio")] : []), ...(asked.video ? [track("video")] : [])]) as unknown as MediaStream);
  });
  vi.stubGlobal("MediaStream", FakeStream);
  vi.stubGlobal("navigator", { mediaDevices: { getUserMedia } });
  return { getUserMedia, answers };
}

/** A connection whose way to the node is left out: what is joined with and sent to it is seen here. */
function connection(cameraOn: boolean) {
  const sent: Record<string, unknown>[] = [];
  const replaceTrack = vi.fn((_t: MediaStreamTrack | null) => Promise.resolve());
  const call = Object.create(CallConnection.prototype) as CallConnection;
  const connect = vi.fn(() => Promise.resolve());
  Object.assign(call, { snapshot: { micOn: true, cameraOn, mutedByOthers: false, deviceProblem: null } as Partial<CallSnapshot>, listeners: new Set(), media: null,
    camera: null, openedCamera: null, touch: null, plan: { camera: {} }, connect, watchHealth: vi.fn(), watchMic: vi.fn(), screenSound: null,
    audioSender: { replaceTrack, getParameters: () => ({}) }, cameraSender: { replaceTrack }, ws: { readyState: WebSocket.OPEN, send: (text: string) => sent.push(JSON.parse(text) as Record<string, unknown>) } });
  return { call, connect, replaceTrack, sent, now: () => (call as unknown as { snapshot: CallSnapshot }).snapshot };
}
afterEach(() => { vi.unstubAllGlobals(); localStorage.clear(); });

describe("in a call without a microphone (BUG-335)", () => {
  it.each([["NotAllowedError", "refused"], ["NotFoundError", "missing"], ["NotReadableError", "busy"]])("joins to listen when both devices fail with %s", async (name, trouble) => {
    devices({ audio: name, video: name });
    const { call, connect, now } = connection(true);
    await call.join("wss://node", "ticket");
    expect(connect).toHaveBeenCalled();
    expect(now()).toMatchObject({ micOn: false, cameraOn: false, micTrouble: trouble, cameraTrouble: trouble });
  });

  it("keeps the camera when only the microphone fails", async () => {
    devices({ audio: "NotFoundError", video: null });
    const { call, now } = connection(true);
    await call.join("wss://node", "ticket");
    expect(now()).toMatchObject({ micOn: false, cameraOn: true, micTrouble: "missing", cameraTrouble: null });
    expect(call.localStream!.getVideoTracks()).toHaveLength(1);
  });

  it("asks for nothing when told not to", async () => {
    const { getUserMedia } = devices({ audio: null, video: null });
    const { call, connect, now } = connection(false);
    await call.join("wss://node", "ticket", undefined, false);
    expect(getUserMedia).not.toHaveBeenCalled();
    expect(connect).toHaveBeenCalled();
    expect(now()).toMatchObject({ micOn: false, cameraOn: false, micTrouble: null });
  });

  it("opens the microphone when I unmute later, without joining again; says why while it cannot", async () => {
    const { answers } = devices({ audio: "NotAllowedError", video: "NotAllowedError" });
    const { call, connect, replaceTrack, sent, now } = connection(false);
    await call.join("wss://node", "ticket");
    call.dismissTrouble();
    expect(now().micTrouble).toBeNull();
    call.setMic(true);
    await vi.waitFor(() => expect(now().micTrouble).toBe("refused"));
    expect(now().micOn).toBe(false);
    answers.audio = null;
    call.setMic(true);
    await vi.waitFor(() => expect(now().micOn).toBe(true));
    expect(now().micTrouble).toBeNull();
    expect(replaceTrack).toHaveBeenLastCalledWith(expect.objectContaining({ kind: "audio", enabled: true }));
    expect(call.localStream!.getAudioTracks()).toHaveLength(1);
    expect(sent.at(-1)).toMatchObject({ type: "state", mic: true });
    expect(connect).toHaveBeenCalledTimes(1);
  });

  it("opens a microphone that stopped again, and stays muted when I changed my mind meanwhile", async () => {
    devices({ audio: null, video: null });
    const { call, now } = connection(false);
    await call.join("wss://node", "ticket");
    const first = call.localStream!.getAudioTracks()[0]!;
    Object.assign(first, { readyState: "ended" });
    call.setMic(false);
    call.setMic(true);
    call.setMic(false);
    await vi.waitFor(() => expect(call.localStream!.getAudioTracks()[0]).not.toBe(first));
    expect(call.localStream!.getAudioTracks()).toHaveLength(1);
    expect(call.localStream!.getAudioTracks()[0]!.enabled).toBe(false);
    expect(now().micOn).toBe(false);
  });

  it("says why the camera did not turn on", async () => {
    const { answers } = devices({ audio: null, video: "NotReadableError" });
    const { call, now } = connection(false);
    await call.join("wss://node", "ticket");
    await call.setCamera(true);
    expect(now()).toMatchObject({ cameraOn: false, cameraTrouble: "busy" });
    answers.video = null;
    await call.setCamera(true);
    expect(now()).toMatchObject({ cameraOn: true, cameraTrouble: null });
  });
});

describe("noise suppression in a call (T-990)", () => {
  it("opens the microphone again without it, muted if I was, and keeps the choice; with it again when that fails", async () => {
    const { getUserMedia } = devices({ audio: null, video: null });
    const { call, replaceTrack } = connection(false);
    await call.join("wss://node", "ticket");
    const first = call.localStream!.getAudioTracks()[0]! as MediaStreamTrack & { getSettings: unknown };
    first.getSettings = () => ({ deviceId: "mic-2" });
    first.enabled = false;
    await call.setNoiseSuppression(false);
    expect(getUserMedia.mock.lastCall![0].audio).toMatchObject({ noiseSuppression: false, echoCancellation: true, deviceId: { ideal: "mic-2" } });
    const second = call.localStream!.getAudioTracks()[0]! as typeof first;
    expect(first.stop).toHaveBeenCalled();
    expect(second.enabled).toBe(false);
    expect(replaceTrack).toHaveBeenLastCalledWith(second);
    expect(readDevicePrefs().noiseSuppression).toBe(false);

    second.getSettings = () => ({});
    getUserMedia.mockImplementationOnce(() => Promise.reject(failure("NotReadableError")));
    await call.setNoiseSuppression(true);
    expect(getUserMedia.mock.lastCall![0].audio).toMatchObject({ noiseSuppression: false });
    expect(readDevicePrefs().noiseSuppression).toBe(false);
    expect(call.localStream!.getAudioTracks()).toHaveLength(1);
  });
});
