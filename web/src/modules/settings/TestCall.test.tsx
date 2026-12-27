import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { TEST_SECONDS, TestCall } from "./TestCall";

const prefs = { microphone: "mic-2", camera: "", speaker: "spk-1", noiseSuppression: true, musicMode: false, echoCancellation: true, spatialAudio: false, secondaryRinger: "", brighten: false, soften: false, autoGain: true, joinMuted: false };
let recorder: { state: string; ondataavailable?: (e: { data: Blob }) => void; onstop?: () => void; start: () => void; stop: () => void; mimeType: string };
const played: { src: string; sink?: string; onended?: () => void }[] = [];
const stopTrack = vi.fn();

beforeEach(() => {
  vi.useFakeTimers();
  Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue({ getTracks: () => [{ stop: stopTrack }] }) } });
  vi.stubGlobal("MediaRecorder", class {
    state = "inactive"; mimeType = "audio/webm"; ondataavailable?: (e: { data: Blob }) => void; onstop?: () => void;
    constructor() { recorder = this as never; }
    start() { this.state = "recording"; }
    stop() { this.state = "inactive"; this.ondataavailable?.({ data: new Blob(["x"]) }); this.onstop?.(); }
  });
  vi.stubGlobal("Audio", class {
    src: string; sink?: string; onended?: () => void; onerror?: () => void;
    constructor(src: string) { this.src = src; played.push(this as never); }
    setSinkId(id: string) { this.sink = id; return Promise.resolve(); }
    play() { return Promise.resolve(); }
    pause() { return undefined; }
  });
  URL.createObjectURL = vi.fn(() => "blob:test");
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => { cleanup(); vi.useRealTimers(); vi.unstubAllGlobals(); played.length = 0; stopTrack.mockClear(); });

describe("test call (T-483)", () => {
  it("records a few seconds from my microphone, plays them back on my speaker and keeps nothing", async () => {
    render(<TestCall prefs={prefs} />);
    await act(async () => { fireEvent.click(screen.getByRole("button", { name: "Make a test call" })); });
    expect(navigator.mediaDevices.getUserMedia).toHaveBeenCalledWith({ audio: expect.objectContaining({ deviceId: { ideal: "mic-2" }, noiseSuppression: true, echoCancellation: true, autoGainControl: true }) });
    expect(screen.getByRole("status").textContent).toContain(`(${TEST_SECONDS} s)`);
    await act(async () => { vi.advanceTimersByTime(TEST_SECONDS * 1000 + 300); });
    expect(recorder.state).toBe("inactive");
    expect(stopTrack).toHaveBeenCalled();
    expect(played).toHaveLength(1);
    expect(played[0]!.sink).toBe("spk-1");
    expect(screen.getByRole("status").textContent).toBe("Playing back what you said");
    act(() => played[0]!.onended?.());
    expect(URL.revokeObjectURL).toHaveBeenCalledWith("blob:test");
    expect(screen.getByRole("button", { name: "Make a test call" })).toBeTruthy();
  });

  it("stops on demand without playing anything back", async () => {
    render(<TestCall prefs={prefs} />);
    await act(async () => { fireEvent.click(screen.getByRole("button", { name: "Make a test call" })); });
    fireEvent.click(screen.getByRole("button", { name: "Stop test" }));
    expect(played).toHaveLength(0);
    expect(stopTrack).toHaveBeenCalled();
    expect(screen.getByRole("button", { name: "Make a test call" })).toBeTruthy();
  });
});
