import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { ApiError } from "../../api/errors";

const guestJoin = vi.fn();
const guestRate = vi.fn(() => Promise.resolve());
vi.mock("../../api/guest", async (original) => ({
  ...(await original<typeof import("../../api/guest")>()),
  guestJoin: (...args: unknown[]) => guestJoin(...args),
  guestRate: (...args: unknown[]) => guestRate(...(args as [])),
}));
// The node connection, without a node: the test closes it as the node would when the meeting ends.
const { listeners, made, joined, left, setMic } = vi.hoisted(() => ({ listeners: [] as ((snapshot: unknown) => void)[], made: vi.fn(),
  joined: vi.fn((..._args: unknown[]): unknown => Promise.resolve()), left: vi.fn(), setMic: vi.fn() }));
vi.mock("../../media/callConnection", async (original) => ({
  ...(await original<typeof import("../../media/callConnection")>()),
  CallConnection: class {
    onQuality: unknown = null;
    subscribe(listener: (snapshot: unknown) => void) { listeners.push(listener); }
    constructor(...args: unknown[]) { made(...args); }
    join(...args: unknown[]) { return joined(...args) as Promise<void>; }
    leave() { left(); }
    setMic(on: boolean) { setMic(on); }
  },
}));
// The call screen has tests of its own; here only what the page gives it.
vi.mock("../../media/CallView", () => ({ CallView: ({ cartCaptions }: { cartCaptions?: boolean }) => <p>{cartCaptions ? "with captions" : "no captions"}</p> }));
/** The guest's devices: both open unless a test says how they fail. */
let failing: string | null = null;
const opened: MediaStreamTrack[] = [];
class FakeStream {
  constructor(private readonly tracks: MediaStreamTrack[] = []) {}
  getTracks() { return this.tracks; }
  getAudioTracks() { return this.tracks.filter((t) => t.kind === "audio"); }
  getVideoTracks() { return this.tracks.filter((t) => t.kind === "video"); }
  removeTrack(t: MediaStreamTrack) { this.tracks.splice(this.tracks.indexOf(t), 1); }
}
beforeEach(() => {
  failing = null;
  opened.length = 0;
  vi.stubGlobal("MediaStream", FakeStream);
  Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { enumerateDevices: () => Promise.resolve([]),
    getUserMedia: (asked: MediaStreamConstraints) => {
      if (failing) return Promise.reject(Object.assign(new Error(failing), { name: failing }));
      const tracks = (["audio", "video"] as const).filter((kind) => asked[kind]).map((kind) => ({ kind, enabled: true, stop: vi.fn() }) as unknown as MediaStreamTrack);
      opened.push(...tracks);
      return Promise.resolve(new FakeStream(tracks));
    } } });
});
afterEach(() => { cleanup(); sessionStorage.clear(); forgetMeetingSecret("123456789012"); vi.clearAllMocks(); vi.unstubAllGlobals(); vi.useRealTimers(); });

const { GuestMeetPage, GUEST_POLL_MS } = await import("./GuestMeetPage");
const { forgetMeetingSecret } = await import("../calendar/meetingSecret");

const show = (onSignIn = vi.fn(), at = "/meet/123456789012") => render(<MemoryRouter initialEntries={[at]}>
  <Routes><Route path="/meet/:code" element={<GuestMeetPage onSignIn={onSignIn} />} /></Routes>
</MemoryRouter>);

const fill = async () => {
  fireEvent.change(screen.getByLabelText("Your name"), { target: { value: " Vy " } });
  fireEvent.change(screen.getByLabelText("Passcode"), { target: { value: "abc123" } });
  fireEvent.click(screen.getByRole("button", { name: "Continue" }));
  await enter();
};
/** The devices, then in. */
const enter = async () => {
  const join = await screen.findByRole("button", { name: "Join now" });
  await vi.waitFor(() => expect((join as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(join);
};

describe("joining a meeting without an account", () => {
  const secret = "Xy9".repeat(10);

  it("asks only for a name when opened from a shared link, also after a reload (T-1000)", async () => {
    guestJoin.mockResolvedValue({ pass: "p", state: 1, title: "Open day", ticket: null });
    show(vi.fn(), `/meet/123456789012#k=${secret}`);
    cleanup();
    show();
    expect(screen.queryByLabelText("Passcode")).toBeNull();
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    await enter();
    expect(await screen.findByText("Open day")).toBeTruthy();
    expect(guestJoin.mock.calls[0]!.slice(0, 3)).toEqual(["123456789012", "Vy", ""]);
    expect(guestJoin.mock.calls[0]![5]).toMatchObject({ linkSecret: secret });
  });

  it("asks for the passcode when the link was renewed since (T-1000)", async () => {
    guestJoin.mockRejectedValueOnce(new ApiError(404, "meeting_not_found", "There is no such meeting."));
    show(vi.fn(), `/meet/123456789012#k=${secret}`);
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    await enter();
    expect((await screen.findByRole("alert")).textContent).toContain("This link no longer works");
    expect(screen.getByLabelText("Passcode")).toBeTruthy();
  });

  it("lets someone go on without a passcode: a town hall's invitation has none (BUG-336)", async () => {
    guestJoin.mockResolvedValue({ pass: "p", state: 0, title: "Town hall", ticket: null });
    show();
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Vy" } });
    expect((screen.getByRole("button", { name: "Continue" }) as HTMLButtonElement).disabled).toBe(false);
    expect((screen.getByLabelText("Passcode") as HTMLInputElement).required).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    await enter();
    expect(await screen.findByText("Town hall")).toBeTruthy();
  });

  it("waits for the meeting to start, then in the lobby, asking again every few seconds, until turned away", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 0, title: "Open day", ticket: null })
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null })
      .mockResolvedValueOnce({ pass: "p", state: 3, title: "Open day", ticket: null });
    show();
    expect(screen.getByText(/marked "Unverified"/)).toBeTruthy();
    await fill();
    expect(await screen.findByText(/has not started yet/)).toBeTruthy();
    expect(guestJoin).toHaveBeenCalledWith("123456789012", "Vy", "abc123", undefined, false, { email: "", emailCode: "", captcha: "" });
    await act(async () => { await vi.advanceTimersByTimeAsync(GUEST_POLL_MS); });
    expect(await screen.findByText("Someone in the meeting will let you in soon.")).toBeTruthy();
    await act(async () => { await vi.advanceTimersByTimeAsync(GUEST_POLL_MS); });
    expect(await screen.findByText("You weren't let into the meeting.")).toBeTruthy();
    expect(guestJoin).toHaveBeenCalledTimes(3);
  });

  it("shows the organisers' lobby chat while waiting in the lobby (T-732)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null, lobbyMessages: [
      { id: "m1", senderId: "o", senderName: "Organiser", text: "Starting in five minutes", sentAt: "2026-12-16T09:00:00Z" }] });
    show();
    await fill();
    const chat = await screen.findByRole("region", { name: "Lobby chat" });
    expect(chat.textContent).toContain("Organiser");
    expect(chat.textContent).toContain("Starting in five minutes");
    expect(chat.querySelector("input")).toBeNull();
  });

  it("shows who is in while waiting in the lobby, when the meeting says so (T-604)", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null, peopleIn: null, organizerIn: null })
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null, peopleIn: 3, organizerIn: false });
    show();
    await fill();
    await screen.findByText("Someone in the meeting will let you in soon.");
    expect(screen.queryByText(/In the meeting:/)).toBeNull();
    await act(async () => { await vi.advanceTimersByTimeAsync(GUEST_POLL_MS); });
    expect(await screen.findByText(/^In the meeting: 3 · /)).toBeTruthy();
  });

  it("shows the meeting's consent message and asks again agreeing to it (T-495)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 4, title: "Open day", ticket: null, consentMessage: "Recorded for training.", consentTitle: "Open day terms" })
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null });
    show();
    await fill();
    expect(await screen.findByText("Recorded for training.")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "Open day terms" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Agree and join" }));
    expect(await screen.findByText("Someone in the meeting will let you in soon.")).toBeTruthy();
    expect(guestJoin).toHaveBeenLastCalledWith("123456789012", "Vy", "abc123", undefined, true, { email: "", emailCode: "", captcha: "" });
  });

  it("verifies my email with a mailed code when the meeting asks, keeping me there after a wrong code (T-605)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 5, title: "Open day", ticket: null })
      .mockResolvedValueOnce({ pass: "p", state: 6, title: "Open day", ticket: null })
      .mockRejectedValueOnce(new ApiError(400, "guest_code_invalid", "That code isn't right. Check the email and try again."))
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null });
    show();
    await fill();
    fireEvent.change(await screen.findByLabelText("Email"), { target: { value: " vy@example.test " } });
    fireEvent.click(screen.getByRole("button", { name: "Send code" }));
    expect(await screen.findByText("We sent a 6-digit code to vy@example.test. It works for 10 minutes.")).toBeTruthy();
    expect(guestJoin).toHaveBeenLastCalledWith("123456789012", "Vy", "abc123", undefined, false, { email: "vy@example.test", emailCode: "", captcha: "" });
    fireEvent.change(screen.getByLabelText("Code"), { target: { value: "12a3456" } });
    expect((screen.getByLabelText("Code") as HTMLInputElement).value).toBe("123456");
    fireEvent.click(screen.getByRole("button", { name: "Verify and join" }));
    expect((await screen.findByRole("alert")).textContent).toBe("That code isn't right. Check the email and try again.");
    expect(screen.getByRole("button", { name: "Send a new code" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Verify and join" }));
    expect(await screen.findByText("Someone in the meeting will let you in soon.")).toBeTruthy();
    expect(guestJoin).toHaveBeenLastCalledWith("123456789012", "Vy", "abc123", undefined, false, { email: "vy@example.test", emailCode: "123456", captcha: "" });
  });

  it("asks for the characters in a CAPTCHA picture when the organiser's policy says so (T-758)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 7, title: "Open day", ticket: null, captchaImage: "data:image/png;base64,AAA" })
      .mockResolvedValueOnce({ pass: "p", state: 7, title: "Open day", ticket: null, captchaImage: "data:image/png;base64,BBB" })
      .mockResolvedValueOnce({ pass: "p", state: 0, title: "Open day", ticket: null });
    show();
    await fill();
    expect((await screen.findByRole("img", { name: "Characters to type" })).getAttribute("src")).toBe("data:image/png;base64,AAA");
    fireEvent.change(screen.getByLabelText("Characters"), { target: { value: " xxxxx " } });
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    expect(await screen.findByText("That wasn't right. Try this picture.")).toBeTruthy();
    expect(guestJoin).toHaveBeenLastCalledWith("123456789012", "Vy", "abc123", undefined, false, { email: "", emailCode: "", captcha: "xxxxx" });
    expect(screen.getByRole("img", { name: "Characters to type" }).getAttribute("src")).toBe("data:image/png;base64,BBB");
    expect((screen.getByLabelText("Characters") as HTMLInputElement).value).toBe("");
    fireEvent.change(screen.getByLabelText("Characters"), { target: { value: "HK7RX" } });
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    expect(await screen.findByText(/has not started yet/)).toBeTruthy();
  });

  it("offers the feedback survey when the meeting ends, unless the organisation turned it off (T-804)", async () => {
    const ticket = { callId: "call-9", ticket: "t", signalUrl: "wss://node", participant: "g1", expiresAt: "", role: 2, permissions: 0, meetingId: "m1" };
    for (const survey of [true, false]) {
      listeners.length = 0;
      guestJoin.mockResolvedValueOnce({ pass: "p", state: 2, title: "Open day", ticket, survey });
      const view = show();
      await fill();
      await vi.waitFor(() => expect(listeners.length).toBe(1));
      act(() => listeners[0]!({ state: "closed", closedReason: "ended" }));
      expect(await screen.findByText("You left the meeting.")).toBeTruthy();
      if (!survey) {
        expect(screen.queryByRole("dialog", { name: "How was the call quality?" })).toBeNull();
        view.unmount();
        continue;
      }
      fireEvent.click(screen.getByRole("button", { name: "Poor" }));
      fireEvent.change(screen.getByLabelText("Tell us more (optional)"), { target: { value: "Choppy sound" } });
      fireEvent.click(screen.getByRole("button", { name: "Send" }));
      expect(guestRate).toHaveBeenCalledWith("123456789012", "call-9", 1, "Choppy sound");
      expect(screen.queryByRole("dialog", { name: "How was the call quality?" })).toBeNull();
      view.unmount();
    }
  });

  it("says why it could not join and offers signing in instead", async () => {
    guestJoin.mockRejectedValue(new ApiError(403, "anonymous_join_disabled", "This meeting does not let people join without an account."));
    const onSignIn = vi.fn();
    show(onSignIn);
    await fill();
    expect((await screen.findByRole("alert")).textContent).toBe("This meeting does not let people join without an account.");
    fireEvent.click(screen.getByRole("button", { name: "Sign in instead" }));
    expect(onSignIn).toHaveBeenCalled();
  });

  const ticket = { callId: "call-9", ticket: "t", signalUrl: "wss://node", participant: "g1", expiresAt: "", role: 2, permissions: 31, meetingId: "m1" };

  it("shows me my devices first and joins with what I chose (BUG-335)", async () => {
    guestJoin.mockResolvedValue({ pass: "p", state: 2, title: "Open day", ticket });
    show();
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Vy" } });
    fireEvent.change(screen.getByLabelText("Passcode"), { target: { value: "abc123" } });
    fireEvent.click(screen.getByRole("button", { name: "Continue" }));
    fireEvent.click(await screen.findByRole("button", { name: "Mute" }));
    expect(screen.getByLabelText("Camera")).toBeTruthy();
    expect(guestJoin).not.toHaveBeenCalled();
    await enter();
    await vi.waitFor(() => expect(joined).toHaveBeenCalled());
    const media = joined.mock.calls[0]![2] as MediaStream;
    expect(media.getTracks()).toEqual(opened);
    await vi.waitFor(() => expect(setMic).toHaveBeenCalledWith(false));
  });

  it("offers the meeting's captions to a guest too, when it has them (T-1038)", async () => {
    for (const cartCaptions of [true, false]) {
      listeners.length = 0;
      guestJoin.mockResolvedValueOnce({ pass: "p", state: 2, title: "Open day", ticket: { ...ticket, cartCaptions } });
      const view = show();
      await fill();
      await vi.waitFor(() => expect(listeners.length).toBe(1));
      act(() => listeners[0]!({ state: "connected" }));
      expect(await screen.findByText(cartCaptions ? "with captions" : "no captions")).toBeTruthy();
      view.unmount();
    }
  });

  it("lets me in to listen when nothing opens, and not to send what the meeting does not allow (BUG-335)", async () => {
    failing = "NotAllowedError";
    guestJoin.mockResolvedValue({ pass: "p", state: 2, title: "Open day", ticket });
    const view = show();
    await fill();
    await vi.waitFor(() => expect(joined).toHaveBeenCalled());
    expect((joined.mock.calls[0]![2] as MediaStream).getTracks()).toHaveLength(0);
    expect(made.mock.calls[0]![2]).toBe(false);
    view.unmount();

    failing = null;
    guestJoin.mockResolvedValue({ pass: "p", state: 2, title: "Open day", ticket: { ...ticket, permissions: 0 } });
    show();
    await fill();
    await vi.waitFor(() => expect(joined).toHaveBeenCalledTimes(2));
    expect((joined.mock.calls[1]![2] as MediaStream).getTracks()).toHaveLength(0);
    expect(joined.mock.calls[1]![3]).toBe(false);
    for (const track of opened) expect(track.stop).toHaveBeenCalled();
  });

  it("says so when the call cannot be reached, instead of connecting for ever; closes the devices when turned away (BUG-335)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 2, title: "Open day", ticket });
    joined.mockImplementationOnce(() => Promise.reject(new Error("signal_unreachable")));
    const view = show();
    await fill();
    expect((await screen.findByRole("alert")).textContent).toBe("The call service cannot be reached. Check your network and try again.");
    expect(left).toHaveBeenCalled();
    view.unmount();

    opened.length = 0;
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 3, title: "Open day", ticket: null });
    show();
    await fill();
    expect(await screen.findByText("You weren't let into the meeting.")).toBeTruthy();
    expect(opened).toHaveLength(2);
    for (const track of opened) expect(track.stop).toHaveBeenCalled();
  });
});
