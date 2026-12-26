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

  it("turns noise suppression off and on; music mode has none (T-990)", () => {
    const onNoiseSuppression = vi.fn();
    const menu = (music: boolean) => <DeviceMenu kind="audio" musicMode={music} onMusicMode={() => undefined} onNoiseSuppression={onNoiseSuppression} onClose={() => undefined} />;
    const { rerender } = render(menu(false));
    const box = screen.getByRole("checkbox", { name: "Noise suppression" }) as HTMLInputElement;
    expect(box.checked).toBe(true);
    fireEvent.click(box);
    expect(onNoiseSuppression).toHaveBeenLastCalledWith(false);
    fireEvent.click(box);
    expect(onNoiseSuppression).toHaveBeenLastCalledWith(true);
    rerender(menu(true));
    expect([box.checked, box.disabled]).toEqual([false, true]);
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

  it("shows me unmirrored in the preview too once mirroring is off (BUG-309)", () => {
    const preview = { getVideoTracks: () => [{}] } as unknown as MediaStream;
    const { rerender } = render(<DeviceMenu kind="video" preview={preview} mirrored={false} onClose={() => undefined} />);
    expect(screen.getByLabelText("Camera preview").className).toContain("is-unmirrored");
    rerender(<DeviceMenu kind="video" preview={preview} mirrored onClose={() => undefined} />);
    expect(screen.getByLabelText("Camera preview").className).not.toContain("is-unmirrored");
  });

  it("offers the touch-ups only where the browser can do them (T-989)", () => {
    const onTouch = vi.fn();
    const { unmount } = render(<DeviceMenu kind="video" onTouch={onTouch} preview={null} onClose={() => undefined} />);
    expect(screen.queryByRole("checkbox", { name: "Brighten my video" })).toBeNull();
    unmount();
    for (const name of ["MediaStreamTrackProcessor", "MediaStreamTrackGenerator", "Worker"]) vi.stubGlobal(name, class {});
    render(<DeviceMenu kind="video" onTouch={onTouch} preview={null} onClose={() => undefined} />);
    fireEvent.click(screen.getByRole("checkbox", { name: "Brighten my video" }));
    expect(onTouch).toHaveBeenLastCalledWith({ brighten: true, soften: false });
    fireEvent.click(screen.getByRole("checkbox", { name: "Soften my video" }));
    expect(onTouch).toHaveBeenLastCalledWith({ brighten: true, soften: true });
  });
});
