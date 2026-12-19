import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useSession } from "../../store/session";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { pron } = vi.hoisted(() => ({ pron: { save: vi.fn().mockResolvedValue(undefined), remove: vi.fn().mockResolvedValue(undefined), url: vi.fn() } }));
vi.mock("../../api/namePronunciation", () => ({ namePronunciationApi: pron }));

/** A recorder that hands over one chunk when stopped. */
class FakeRecorder {
  state = "inactive"; mimeType = "audio/webm"; ondataavailable: ((event: { data: Blob }) => void) | null = null; onstop: (() => void) | null = null;
  constructor(public stream: MediaStream) {}
  start() { this.state = "recording"; }
  stop() { this.state = "inactive"; this.ondataavailable?.({ data: new Blob(["x"], { type: "audio/webm" }) }); this.onstop?.(); }
}
const stopTrack = vi.fn();
beforeEach(() => {
  vi.stubGlobal("MediaRecorder", FakeRecorder);
  Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue({ getTracks: () => [{ stop: stopTrack }] }) } });
  URL.createObjectURL = vi.fn(() => "blob:take");
  URL.revokeObjectURL = vi.fn();
  useSession.setState({ me: { userId: "me", namePronunciation: true } as never });
});
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.unstubAllGlobals(); });

const { NamePronunciationCard } = await import("./NamePronunciationCard");

describe("name pronunciation (T-751)", () => {
  it("records, previews and saves; a saved one is deleted after Yes, delete", async () => {
    pron.url.mockResolvedValueOnce(null).mockResolvedValue("blob:saved");
    render(<NamePronunciationCard />);
    fireEvent.click(await screen.findByRole("button", { name: "settings.pronunciation.record" }));
    fireEvent.click(await screen.findByRole("button", { name: "settings.pronunciation.stop" }));
    expect(stopTrack).toHaveBeenCalled();
    expect(screen.getByLabelText("settings.pronunciation.preview")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "settings.pronunciation.save" }));
    await waitFor(() => expect(pron.save).toHaveBeenCalledWith(expect.any(Blob)));
    expect(await screen.findByLabelText("settings.pronunciation.saved")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "settings.pronunciation.delete" }));
    fireEvent.click(screen.getByRole("button", { name: "settings.pronunciation.yesDelete" }));
    await waitFor(() => expect(pron.remove).toHaveBeenCalled());
    expect(screen.queryByLabelText("settings.pronunciation.saved")).toBeNull();
  });

  it("is not offered when the organisation turned it off", () => {
    useSession.setState({ me: { userId: "me", namePronunciation: false } as never });
    const { container } = render(<NamePronunciationCard />);
    expect(container.textContent).toBe("");
  });
});
