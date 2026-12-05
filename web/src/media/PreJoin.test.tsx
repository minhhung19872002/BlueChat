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

afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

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
    expect((getUserMedia.mock.calls[1]![0].audio as MediaTrackConstraints).deviceId).toEqual({ exact: "mic-2" });
    expect(mic.stop).toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "Mute" }));
    fireEvent.click(screen.getByRole("button", { name: "Join now" }));
    expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: false, cameraOn: true }));
    expect(mic.enabled).toBe(false);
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
});
