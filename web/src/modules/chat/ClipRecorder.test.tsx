import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ClipRecorder } from "./ClipRecorder";

const trimClip = vi.fn((_blob: Blob, _video: boolean, _from: number, _to: number) => Promise.resolve(new Blob(["cut"], { type: "video/webm" })));
vi.mock("./clipTrim", async (original) => ({
  ...(await original<typeof import("./clipTrim")>()),
  canTrim: () => true,
  trimClip: (blob: Blob, video: boolean, from: number, to: number) => trimClip(blob, video, from, to),
}));

class FakeRecorder {
  static last: FakeRecorder | null = null;
  static isTypeSupported = (type: string) => type.startsWith("video/webm") || type.startsWith("audio/webm");
  state: "inactive" | "recording" | "paused" = "inactive";
  mimeType: string;
  ondataavailable: ((event: { data: Blob }) => void) | null = null;
  onstop: (() => void) | null = null;
  calls: string[] = [];
  constructor(public stream: unknown, options?: { mimeType?: string }) { this.mimeType = options?.mimeType ?? ""; FakeRecorder.last = this; }
  start() { this.state = "recording"; this.calls.push("start"); }
  pause() { this.state = "paused"; this.calls.push("pause"); }
  resume() { this.state = "recording"; this.calls.push("resume"); }
  stop() {
    this.state = "inactive";
    this.calls.push("stop");
    this.ondataavailable?.({ data: new Blob(["clip"], { type: this.mimeType }) });
    this.onstop?.();
  }
}

const stopTrack = vi.fn();
const getUserMedia = vi.fn((_c: MediaStreamConstraints) => Promise.resolve({ getTracks: () => [{ stop: stopTrack }] } as unknown as MediaStream));

describe("ClipRecorder (T-462)", () => {
  beforeEach(() => {
    vi.stubGlobal("MediaRecorder", FakeRecorder);
    Object.defineProperty(navigator, "mediaDevices", { value: { getUserMedia }, configurable: true });
    URL.createObjectURL = vi.fn(() => "blob:clip");
    URL.revokeObjectURL = vi.fn();
    getUserMedia.mockReset();
    getUserMedia.mockImplementation(() => Promise.resolve({ getTracks: () => [{ stop: stopTrack }], getAudioTracks: () => [] } as unknown as MediaStream));
    FakeRecorder.last = null;
    stopTrack.mockClear();
  });
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.useRealTimers(); });

  it("records, pauses, continues and stops a video clip, then hands it over as a file", async () => {
    const onDone = vi.fn();
    const onClose = vi.fn();
    render(<ClipRecorder onDone={onDone} onClose={onClose} />);
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledWith({ audio: true, video: true }));
    await waitFor(() => expect((screen.getByRole("button", { name: "Start recording" }) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    expect(FakeRecorder.last!.mimeType).toBe("video/webm;codecs=vp8,opus");
    fireEvent.click(screen.getByRole("button", { name: "Pause" }));
    fireEvent.click(screen.getByRole("button", { name: "Continue recording" }));
    expect(stopTrack).not.toHaveBeenCalled(); // the camera stays on while recording
    fireEvent.click(screen.getByRole("button", { name: "Stop" }));
    expect(FakeRecorder.last!.calls).toEqual(["start", "pause", "resume", "stop"]);
    expect(stopTrack).toHaveBeenCalled();
    expect(screen.getByLabelText("Recorded clip")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    const file = onDone.mock.calls[0]![0] as File;
    expect(file.type).toBe("video/webm");
    expect(file.name).toMatch(/^video-clip-.*\.webm$/);
    expect(onClose).toHaveBeenCalled();
  });

  it("records audio only with the camera off, and records again after deleting a take", async () => {
    render(<ClipRecorder onDone={vi.fn()} onClose={vi.fn()} />);
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole("button", { name: "Camera" }));
    await waitFor(() => expect(getUserMedia).toHaveBeenLastCalledWith({ audio: true, video: false }));
    await waitFor(() => expect((screen.getByRole("button", { name: "Start recording" }) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    expect(FakeRecorder.last!.mimeType).toBe("audio/webm;codecs=opus");
    fireEvent.click(screen.getByRole("button", { name: "Stop" }));
    const calls = getUserMedia.mock.calls.length;
    fireEvent.click(screen.getByRole("button", { name: "Delete and record again" }));
    await waitFor(() => expect(getUserMedia.mock.calls.length).toBe(calls + 1));
    expect(screen.getByRole("button", { name: "Start recording" })).toBeTruthy();
  });

  it("records the screen with the microphone, and stops when sharing ends (T-464)", async () => {
    const listeners: Record<string, () => void> = {};
    const screenTrack = { kind: "video", stop: vi.fn(), addEventListener: (name: string, fn: () => void) => { listeners[name] = fn; } };
    const getDisplayMedia = vi.fn(() => Promise.resolve({ getVideoTracks: () => [screenTrack], getTracks: () => [screenTrack] } as unknown as MediaStream));
    Object.defineProperty(navigator, "mediaDevices", { value: { getUserMedia, getDisplayMedia }, configurable: true });
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} getTracks() { return this.tracks; } });
    getUserMedia.mockImplementation(() => Promise.resolve({ getTracks: () => [{ stop: stopTrack }], getAudioTracks: () => [{ kind: "audio", stop: stopTrack }] } as unknown as MediaStream));
    const onDone = vi.fn();
    render(<ClipRecorder onDone={onDone} onClose={vi.fn()} />);
    fireEvent.click(await screen.findByRole("button", { name: "Screen" }));
    expect(screen.queryByRole("button", { name: "Camera" })).toBeNull();
    await waitFor(() => expect(getUserMedia).toHaveBeenLastCalledWith({ audio: true, video: false }));
    const start = screen.getByRole("button", { name: "Start screen recording" }) as HTMLButtonElement;
    await waitFor(() => expect(start.disabled).toBe(false));
    fireEvent.click(start);
    await waitFor(() => expect(FakeRecorder.last?.state).toBe("recording"));
    expect(getDisplayMedia).toHaveBeenCalledWith({ video: true, audio: false });
    expect((FakeRecorder.last!.stream as { tracks: { kind: string }[] }).tracks.map((track) => track.kind)).toEqual(["video", "audio"]);
    act(() => listeners.ended!()); // "Stop sharing" in the browser's bar
    expect(FakeRecorder.last!.calls).toContain("stop");
    expect(screenTrack.stop).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    expect((onDone.mock.calls[0]![0] as File).name).toMatch(/^screen-clip-.*\.webm$/);
  });

  it("trims a recorded clip between two points before it goes (T-465)", async () => {
    vi.useFakeTimers({ toFake: ["Date", "setInterval", "clearInterval"] });
    const onDone = vi.fn();
    render(<ClipRecorder onDone={onDone} onClose={vi.fn()} />);
    await act(async () => { await Promise.resolve(); await Promise.resolve(); });
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    act(() => { vi.advanceTimersByTime(10_000); });
    fireEvent.click(screen.getByRole("button", { name: "Stop" }));
    fireEvent.click(screen.getByRole("button", { name: "Trim" }));
    fireEvent.change(screen.getByRole("spinbutton", { name: "Start (seconds)" }), { target: { value: "2" } });
    fireEvent.change(screen.getByRole("spinbutton", { name: "End (seconds)" }), { target: { value: "2.2" } });
    expect((screen.getByRole("button", { name: "Confirm trim" }) as HTMLButtonElement).disabled).toBe(true); // too short
    fireEvent.change(screen.getByRole("spinbutton", { name: "End (seconds)" }), { target: { value: "7.5" } });
    // The two ends can be dragged too (T-472): the handles follow the boxes, and a moved handle sets its box.
    const [fromHandle, toHandle] = screen.getAllByRole("slider");
    expect([fromHandle!.getAttribute("aria-valuenow"), toHandle!.getAttribute("aria-valuenow")]).toEqual(["2", "7.5"]);
    fireEvent.keyDown(fromHandle!, { key: "ArrowLeft", keyCode: 37 });
    expect((screen.getByRole("spinbutton", { name: "Start (seconds)" }) as HTMLInputElement).value).toBe("1.9");
    fireEvent.change(screen.getByRole("spinbutton", { name: "Start (seconds)" }), { target: { value: "2" } });
    vi.useRealTimers();
    fireEvent.click(screen.getByRole("button", { name: "Confirm trim" }));
    await waitFor(() => expect(screen.getByText("0:05 / 1:00")).toBeTruthy());
    expect(trimClip).toHaveBeenCalledWith(expect.any(Blob), true, 2, 7.5);
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    expect(await (onDone.mock.calls[0]![0] as File).text()).toBe("cut");
  });

  it("stops by itself at one minute", async () => {
    vi.useFakeTimers({ toFake: ["Date", "setInterval", "clearInterval"] });
    render(<ClipRecorder onDone={vi.fn()} onClose={vi.fn()} />);
    await act(async () => { await Promise.resolve(); await Promise.resolve(); });
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    act(() => { vi.advanceTimersByTime(60_200); });
    expect(FakeRecorder.last!.calls).toContain("stop");
    expect(screen.getByText("1:00 / 1:00")).toBeTruthy();
  });
});

describe("clips as the messaging policy allows (T-633)", () => {
  beforeEach(() => {
    vi.stubGlobal("MediaRecorder", FakeRecorder);
    Object.defineProperty(navigator, "mediaDevices", { value: { getUserMedia }, configurable: true });
    getUserMedia.mockReset();
    getUserMedia.mockImplementation(() => Promise.resolve({ getTracks: () => [{ stop: stopTrack }], getAudioTracks: () => [] } as unknown as MediaStream));
  });
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it("records audio only, with no camera or screen choice, when video messages are off", async () => {
    render(<ClipRecorder video={false} onDone={vi.fn()} onClose={vi.fn()} />);
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledWith({ audio: true, video: false }));
    expect(screen.queryByRole("button", { name: "Camera" })).toBeNull();
    expect(screen.queryByRole("button", { name: /screen/i })).toBeNull();
  });

  it("keeps the camera on, with no audio-only choice, when audio messages are off", async () => {
    render(<ClipRecorder audio={false} onDone={vi.fn()} onClose={vi.fn()} />);
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledWith({ audio: true, video: true }));
    expect(screen.queryByRole("button", { name: "Camera" })).toBeNull();
  });
});
