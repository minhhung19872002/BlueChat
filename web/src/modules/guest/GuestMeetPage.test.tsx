import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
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
const { listeners } = vi.hoisted(() => ({ listeners: [] as ((snapshot: unknown) => void)[] }));
vi.mock("../../media/callConnection", async (original) => ({
  ...(await original<typeof import("../../media/callConnection")>()),
  CallConnection: class {
    onQuality: unknown = null;
    subscribe(listener: (snapshot: unknown) => void) { listeners.push(listener); }
    join() { return Promise.resolve(); }
    leave() { /* nothing to close */ }
  },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.useRealTimers(); });

const { GuestMeetPage, GUEST_POLL_MS } = await import("./GuestMeetPage");

const show = (onSignIn = vi.fn()) => render(<MemoryRouter initialEntries={["/meet/123456789012"]}>
  <Routes><Route path="/meet/:code" element={<GuestMeetPage onSignIn={onSignIn} />} /></Routes>
</MemoryRouter>);

const fill = () => {
  fireEvent.change(screen.getByLabelText("Your name"), { target: { value: " Vy " } });
  fireEvent.change(screen.getByLabelText("Passcode"), { target: { value: "abc123" } });
  fireEvent.click(screen.getByRole("button", { name: "Join now" }));
};

describe("joining a meeting without an account", () => {
  it("waits for the meeting to start, then in the lobby, asking again every few seconds, until turned away", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 0, title: "Open day", ticket: null })
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null })
      .mockResolvedValueOnce({ pass: "p", state: 3, title: "Open day", ticket: null });
    show();
    expect(screen.getByText(/marked "Unverified"/)).toBeTruthy();
    fill();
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
    fill();
    const chat = await screen.findByRole("region", { name: "Lobby chat" });
    expect(chat.textContent).toContain("Organiser");
    expect(chat.textContent).toContain("Starting in five minutes");
    expect(chat.querySelector("input")).toBeNull();
  });

  it("shows the meeting's consent message and asks again agreeing to it (T-495)", async () => {
    guestJoin.mockResolvedValueOnce({ pass: "p", state: 4, title: "Open day", ticket: null, consentMessage: "Recorded for training." })
      .mockResolvedValueOnce({ pass: "p", state: 1, title: "Open day", ticket: null });
    show();
    fill();
    expect(await screen.findByText("Recorded for training.")).toBeTruthy();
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
    fill();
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
    fill();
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
      fill();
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
    fill();
    expect((await screen.findByRole("alert")).textContent).toBe("This meeting does not let people join without an account.");
    fireEvent.click(screen.getByRole("button", { name: "Sign in instead" }));
    expect(onSignIn).toHaveBeenCalled();
  });
});
