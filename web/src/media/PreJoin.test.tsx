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
    removeTrack: (t: MediaStreamTrack) => { tracks.splice(tracks.indexOf(t), 1); },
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

  it("remembers whether I joined muted last time, not what Don't use audio did (T-1028)", async () => {
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn(() => Promise.resolve(stream([track("audio")]))), enumerateDevices: () => Promise.resolve([]) } });
    const open = async () => {
      cleanup();
      render(<PreJoin title="Standup" onJoin={() => undefined} onCancel={() => undefined} />);
      await waitFor(() => expect((screen.getByRole("button", { name: "Join now" }) as HTMLButtonElement).disabled).toBe(false));
    };
    await open();
    fireEvent.click(screen.getByRole("radio", { name: "Don't use audio" }));
    await open();
    fireEvent.click(screen.getByRole("button", { name: "Mute" }));
    await open();
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    await open();
    expect(screen.getByRole("button", { name: "Mute" })).toBeTruthy();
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

  const refused = (name = "NotAllowedError") => Object.assign(new Error(name), { name });
  const join = () => screen.getByRole("button", { name: "Join now" }) as HTMLButtonElement;

  it.each([["NotAllowedError", /doesn't let this site use your microphone/], ["NotFoundError", /No microphone was found/], ["NotReadableError", /microphone couldn't be opened/]])(
    "lets me join to listen when no device opens (%s), and says why (BUG-335)", async (name, words) => {
      vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
      vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn(() => Promise.reject(refused(name))), enumerateDevices: () => Promise.resolve([]) } });
      const onJoin = vi.fn();
      render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
      expect((await screen.findByRole("alert")).textContent).toMatch(words);
      expect(join().disabled).toBe(false);
      expect(screen.getByRole("button", { name: "Unmute" })).toBeTruthy();
      fireEvent.click(join());
      expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: false, cameraOn: false }));
    });

  it("opens the microphone once it is allowed, from its button (BUG-335)", async () => {
    vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
    let allowed = false;
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn((c: MediaStreamConstraints) => allowed && !c.video ? Promise.resolve(stream([track("audio")])) : Promise.reject(refused())),
      enumerateDevices: () => Promise.resolve([]) } });
    const onJoin = vi.fn();
    render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
    await screen.findByText(/use your microphone/);
    allowed = true;
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    expect(await screen.findByRole("button", { name: "Mute" })).toBeTruthy();
    expect(screen.queryByText(/use your microphone/)).toBeNull();
    fireEvent.click(join());
    expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: true, cameraOn: false }));
  });

  it("asks for no microphone with Don't use audio, and for nothing with the camera off too (BUG-335)", async () => {
    vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
    const mic = track("audio");
    const getUserMedia = vi.fn((c: MediaStreamConstraints) => Promise.resolve(stream([...(c.audio ? [mic] : []), ...(c.video ? [track("video")] : [])])));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia, enumerateDevices: () => Promise.resolve([]) } });
    const onJoin = vi.fn();
    render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
    await waitFor(() => expect(join().disabled).toBe(false));
    fireEvent.click(screen.getByRole("radio", { name: "Don't use audio" }));
    expect(mic.stop).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Turn camera off" }));
    await waitFor(() => expect(join().disabled).toBe(false));
    expect(getUserMedia).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole("alert")).toBeNull();
    fireEvent.click(join());
    const choice = onJoin.mock.calls[0]![0] as { media: MediaStream; noAudio: boolean };
    expect(choice.noAudio).toBe(true);
    expect(choice.media.getTracks()).toHaveLength(0);
  });

  it("does not leave me stuck while the browser still asks (BUG-335)", async () => {
    vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: () => new Promise(() => undefined), enumerateDevices: () => Promise.resolve([]) } });
    const onJoin = vi.fn();
    render(<PreJoin title="Standup" onJoin={onJoin} onCancel={() => undefined} />);
    expect(join().disabled).toBe(true);
    fireEvent.click(await screen.findByRole("button", { name: "Join without them" }, { timeout: 4000 }));
    expect(onJoin).toHaveBeenCalledWith(expect.objectContaining({ micOn: false, cameraOn: false }));
  });
});
