import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { readDevicePrefs } from "../../media/devicePrefs";
import { DeviceSettings } from "./DeviceSettings";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); localStorage.removeItem("bc.devices"); });

describe("Settings > Devices (T-468)", () => {
  it("keeps the chosen microphone and noise suppression, and opens the devices only to check them", async () => {
    const stop = vi.fn();
    const getUserMedia = vi.fn((_c: MediaStreamConstraints) => Promise.resolve({ getTracks: () => [{ stop }], getAudioTracks: () => [] } as unknown as MediaStream));
    const enumerateDevices = vi.fn(() => Promise.resolve([
      { kind: "audioinput", deviceId: "mic-2", label: "Headset" }, { kind: "videoinput", deviceId: "cam-1", label: "Webcam" },
    ] as MediaDeviceInfo[]));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia, enumerateDevices } });
    render(<DeviceSettings />);
    await waitFor(() => expect(enumerateDevices).toHaveBeenCalled());
    expect(getUserMedia).not.toHaveBeenCalled();

    fireEvent.mouseDown(screen.getByRole("combobox", { name: "Microphone" }));
    fireEvent.click(await screen.findByTitle("Headset"));
    expect(readDevicePrefs().microphone).toBe("mic-2");
    fireEvent.click(screen.getByRole("switch", { name: "Noise suppression" }));
    expect(readDevicePrefs().noiseSuppression).toBe(false);

    await act(async () => { fireEvent.click(screen.getByRole("button", { name: "Check my devices" })); });
    await waitFor(() => expect(getUserMedia).toHaveBeenCalled());
    const asked = getUserMedia.mock.calls[0]![0];
    expect((asked.audio as MediaTrackConstraints).deviceId).toEqual({ ideal: "mic-2" });
    expect((asked.audio as MediaTrackConstraints).noiseSuppression).toBe(false);
    expect(screen.getByLabelText("Camera preview")).toBeTruthy();
    expect(screen.getByRole("meter", { name: "Microphone level" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Stop checking" }));
    await waitFor(() => expect(stop).toHaveBeenCalled());
  });
});
