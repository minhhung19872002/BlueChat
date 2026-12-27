import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { readDevicePrefs } from "../../media/devicePrefs";
import { DeviceSettings } from "./DeviceSettings";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.unstubAllGlobals(); localStorage.removeItem("bc.devices"); });

describe("Settings > Devices (T-468)", () => {
  it("turns on high-fidelity music mode: no noise suppression, echo cancellation can be turned off (T-499)", async () => {
    const enumerateDevices = vi.fn(() => Promise.resolve([] as MediaDeviceInfo[]));
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn(), enumerateDevices } });
    render(<DeviceSettings />);
    await waitFor(() => expect(enumerateDevices).toHaveBeenCalled());
    expect(screen.queryByRole("switch", { name: "Echo cancellation" })).toBeNull();
    fireEvent.click(screen.getByRole("switch", { name: "High-fidelity music mode" }));
    expect(readDevicePrefs().musicMode).toBe(true);
    const noise = screen.getByRole("switch", { name: "Noise suppression" });
    expect(noise.getAttribute("aria-checked")).toBe("false");
    expect((noise as HTMLButtonElement).disabled).toBe(true);
    const echo = screen.getByRole("switch", { name: "Echo cancellation" });
    expect(echo.getAttribute("aria-checked")).toBe("true");
    fireEvent.click(echo);
    expect(readDevicePrefs().echoCancellation).toBe(false);
  });

  it("offers the camera touch-ups where the browser can do them, and keeps the choice (T-989)", () => {
    vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: vi.fn(), enumerateDevices: () => Promise.resolve([]) } });
    render(<DeviceSettings />);
    expect(screen.queryByRole("switch", { name: "Brighten my video" })).toBeNull();
    cleanup();
    for (const name of ["MediaStreamTrackProcessor", "MediaStreamTrackGenerator", "Worker"]) vi.stubGlobal(name, class {});
    render(<DeviceSettings />);
    fireEvent.click(screen.getByRole("switch", { name: "Brighten my video" }));
    expect(readDevicePrefs()).toMatchObject({ brighten: true, soften: false });
  });

  it("keeps the chosen microphone and noise suppression, and opens the devices only to check them", async () => {
    const stop = vi.fn();
    const getUserMedia = vi.fn((_c: MediaStreamConstraints) => Promise.resolve({ getTracks: () => [{ stop }], getAudioTracks: () => [], getVideoTracks: () => [] } as unknown as MediaStream));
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
    fireEvent.click(screen.getByRole("switch", { name: "Level my microphone automatically" })); // T-1029
    expect(readDevicePrefs().autoGain).toBe(false);

    await act(async () => { fireEvent.click(screen.getByRole("button", { name: "Check my devices" })); });
    await waitFor(() => expect(getUserMedia).toHaveBeenCalled());
    const asked = getUserMedia.mock.calls[0]![0];
    expect((asked.audio as MediaTrackConstraints).deviceId).toEqual({ ideal: "mic-2" });
    expect((asked.audio as MediaTrackConstraints).noiseSuppression).toBe(false);
    expect((asked.audio as MediaTrackConstraints).autoGainControl).toBe(false);
    expect(screen.getByLabelText("Camera preview")).toBeTruthy();
    expect(screen.getByRole("meter", { name: "Microphone level" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Stop checking" }));
    await waitFor(() => expect(stop).toHaveBeenCalled());
  });
});
