import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { DeviceMenu } from "./DeviceMenu";
import { readDevicePrefs } from "./devicePrefs";

const devices = [
  { kind: "audioinput", deviceId: "mic-1", label: "Desk mic" },
  { kind: "audioinput", deviceId: "mic-2", label: "Headset mic" },
  { kind: "videoinput", deviceId: "cam-1", label: "Front camera" },
  { kind: "videoinput", deviceId: "cam-2", label: "" },
] as MediaDeviceInfo[];

beforeEach(() => {
  vi.stubGlobal("navigator", { ...navigator, mediaDevices: { enumerateDevices: vi.fn().mockResolvedValue(devices) } });
});
afterEach(() => { cleanup(); vi.unstubAllGlobals(); localStorage.clear(); });

describe("device dropdowns in a call (T-678)", () => {
  it("chooses another microphone and turns music mode on; Escape closes", async () => {
    const onMicrophone = vi.fn();
    const onMusicMode = vi.fn();
    const onClose = vi.fn();
    render(<DeviceMenu kind="audio" onMicrophone={onMicrophone} musicMode={false} onMusicMode={onMusicMode} onClose={onClose} />);
    expect(screen.getByRole("dialog", { name: "Sound settings" })).toBeTruthy();
    await screen.findByRole("option", { name: "Headset mic" });
    fireEvent.change(screen.getByLabelText("Microphone"), { target: { value: "mic-2" } });
    expect(onMicrophone).toHaveBeenCalledWith("mic-2");
    expect((screen.getByLabelText("Microphone") as HTMLSelectElement).value).toBe("mic-2");
    fireEvent.click(screen.getByRole("checkbox", { name: "High-fidelity music mode" }));
    expect(onMusicMode).toHaveBeenCalledWith(true);
    fireEvent.keyDown(window, { key: "Escape" });
    expect(onClose).toHaveBeenCalled();
  });

  it("lists the cameras, names one without a label, and asks for the camera to preview", async () => {
    const onCamera = vi.fn();
    render(<DeviceMenu kind="video" onCamera={onCamera} preview={null} onClose={() => undefined} />);
    expect(screen.getByRole("dialog", { name: "Video settings" })).toBeTruthy();
    await screen.findByRole("option", { name: "Front camera" });
    expect(screen.getByRole("option", { name: "Camera 2" })).toBeTruthy();
    expect(screen.queryByRole("option", { name: "Desk mic" })).toBeNull();
    fireEvent.change(screen.getByLabelText("Camera"), { target: { value: "cam-1" } });
    expect(onCamera).toHaveBeenCalledWith("cam-1");
    expect(screen.getByText("Turn your camera on to see a preview.")).toBeTruthy();
    expect(readDevicePrefs().camera).toBe("");
  });
});
