import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { PreJoin } from "./PreJoin";

function track(kind: "audio" | "video") {
  return { kind, enabled: true, stop: vi.fn() } as unknown as MediaStreamTrack;
}

function stream(tracks: MediaStreamTrack[]) {
  return {
    getTracks: () => tracks, getAudioTracks: () => tracks.filter((t) => t.kind === "audio"), getVideoTracks: () => tracks.filter((t) => t.kind === "video"),
  } as unknown as MediaStream;
}

afterEach(() => { cleanup(); vi.unstubAllGlobals(); localStorage.removeItem("bc.devices"); });

describe("before joining a meeting", () => {
  it("opens the devices, lists them, and hands over the stream with the microphone as chosen", async () => {
    const mic = track("audio");
    const cam = track("video");
    const getUserMedia = vi.fn((_c: MediaStreamConstraints) => Promise.resolve(stream([mic, cam])));
    const enumerateDevices = vi.fn(() => Promise.resolve([
      { kind: "audioinput", deviceId: "mic-2", label: "Headset" }, { kind: "videoinput", deviceId: "cam-1", label: "Webcam" },
    ] as MediaDeviceInfo[]));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia, enumerateDevices } });
    const onJoin = vi.fn();
    render(<PreJoin title="Sprint review" onJoin={onJoin} onCancel={() => undefined} />);
    expect(await screen.findByRole("option", { name: "Headset" })).toBeTruthy();
    expect(screen.getByRole("region", { name: "Join Sprint review" })).toBeTruthy();

    // Choosing another microphone opens it (and closes the first stream).
    await act(async () => { fireEvent.change(screen.getByLabelText("Microphone"), { target: { value: "mic-2" } }); });
    await waitFor(() => expect(getUserMedia).toHaveBeenCalledTimes(2));
    expect((getUserMedia.mock.calls[1]![0].audio as MediaTrackConstraints).deviceId).toEqual({ ideal: "mic-2" });
    // The choice is kept for the next time (T-468).
    expect(JSON.parse(localStorage.getItem("bc.devices")!).microphone).toBe("mic-2");
    expect(mic.stop).toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Mute" }));
    fireEvent.click(screen.getByRole("button", { name: "Join now" }));
    expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: false, cameraOn: true }));
    expect(mic.enabled).toBe(false);
  });

  it("joins muted and without sound with Don't use audio; unmuting takes it back (T-700)", async () => {
    const mic = track("audio");
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn(() => Promise.resolve(stream([mic]))), enumerateDevices: () => Promise.resolve([]) } });
    const onJoin = vi.fn();
    render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
    await waitFor(() => expect((screen.getByRole("button", { name: "Join now" }) as HTMLButtonElement).disabled).toBe(false));
    expect((screen.getByRole("radio", { name: "Computer audio" }) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("radio", { name: "Don't use audio" }));
    expect(screen.getByRole("button", { name: "Unmute" }).getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(screen.getByRole("button", { name: "Join now" }));
    expect(onJoin).toHaveBeenLastCalledWith(expect.objectContaining({ micOn: false, noAudio: true }));
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    expect((screen.getByRole("radio", { name: "Computer audio" }) as HTMLInputElement).checked).toBe(true);
  });

  it("goes on with the microphone alone when the camera cannot be opened", async () => {
    const mic = track("audio");
    const getUserMedia = vi.fn((c: MediaStreamConstraints) => c.video ? Promise.reject(new Error("NotReadableError")) : Promise.resolve(stream([mic])));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia, enumerateDevices: () => Promise.resolve([]) } });
    const onJoin = vi.fn();
    render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
    expect(await screen.findByText("Your camera is off")).toBeTruthy();
    await waitFor(() => expect((screen.getByRole("button", { name: "Join now" }) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole("button", { name: "Join now" }));
    expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: true, cameraOn: false }));
  });

  it("starts with the devices chosen in Settings, without failing when one is gone (T-468)", async () => {
    localStorage.setItem("bc.devices", JSON.stringify({ microphone: "mic-9", camera: "cam-9", speaker: "", noiseSuppression: false }));
    const getUserMedia = vi.fn((_c: MediaStreamConstraints) => Promise.resolve(stream([track("audio"), track("video")])));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia, enumerateDevices: () => Promise.resolve([]) } });
    render(<PreJoin title="Standup" onJoin={vi.fn()} onCancel={() => undefined} />);
    await waitFor(() => expect(getUserMedia).toHaveBeenCalled());
    const asked = getUserMedia.mock.calls[0]![0];
    expect((asked.audio as MediaTrackConstraints).deviceId).toEqual({ ideal: "mic-9" });
    expect((asked.audio as MediaTrackConstraints).noiseSuppression).toBe(false);
    expect((asked.video as MediaTrackConstraints).deviceId).toEqual({ ideal: "cam-9" });
  });
});
