import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { IncomingCall } from "./IncomingCall";
import { useSession } from "../store/session";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const startRing = vi.fn((_tone: string) => () => undefined);
const startWaitingBeep = vi.fn(() => () => undefined);
vi.mock("./ringtone", () => ({ startRing: (tone: string) => startRing(tone), startWaitingBeep: () => startWaitingBeep() }));
let speaks = true;
vi.mock("../layout/voice", () => ({ useSpeaks: () => speaks }));
afterEach(cleanup);

const noop = () => undefined;

describe("an incoming call", () => {
  it("says for whom it rings when the call was forwarded or rings a call group (T-528)", () => {
    render(<IncomingCall callerName="Alice" video={false} onBehalfOf="Bob" onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.onBehalfOf")).toBeTruthy();
  });

  it("says which group it rings in, and only that it is a group call when the group has no name (T-942)", () => {
    const { rerender } = render(<IncomingCall callerName="Alice" video groupCall place="Kho" onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.inGroup")).toBeTruthy();
    rerender(<IncomingCall callerName="Alice" video groupCall onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.groupCall")).toBeTruthy();
    rerender(<IncomingCall callerName="Alice" video onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.queryByText("call.groupCall")).toBeNull();
  });

  it("rings on the desktop app's card, is answered from it, and tells it when the ringing is over (T-945)", () => {
    const posted: { type: string }[] = [];
    let say = (_event: { data: unknown }) => undefined as void;
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: (m: string) => posted.push(JSON.parse(m) as { type: string }),
      addEventListener: (_: string, l: typeof say) => { say = l; }, removeEventListener: () => undefined } };
    const onAccept = vi.fn(), onDecline = vi.fn(), onReply = vi.fn();
    const { unmount } = render(<IncomingCall callId="c1" callerName="Alice" video groupCall place="Kho" onAccept={onAccept} onDecline={onDecline} onReply={onReply} />);
    expect(posted).toEqual([{ type: "ring", call: "c1", title: "call.incomingVideo", body: "call.inGroup", buttons: ["call.decline", "call.acceptAudio", "call.acceptVideo"],
      replies: ["call.reply", "call.replyLater", "call.replyBusy", "call.replyText"] }]);
    say({ data: { type: "ringAnswer", call: "other", body: "video" } });
    expect(onAccept).not.toHaveBeenCalled();
    say({ data: { type: "ringAnswer", call: "c1", body: "video" } });
    expect(onAccept).toHaveBeenCalledWith(true);
    say({ data: { type: "ringAnswer", call: "c1", body: "decline" } });
    expect(onDecline).toHaveBeenCalledTimes(1);
    // Declined with a message on the card (T-1036): only this call's, and only with words.
    say({ data: { type: "ringReply", call: "other", body: "later" } });
    say({ data: { type: "ringReply", call: "c1", body: "  " } });
    expect(onReply).not.toHaveBeenCalled();
    say({ data: { type: "ringReply", call: "c1", body: "later " } });
    expect(onReply).toHaveBeenCalledWith("later");
    unmount();
    expect(posted.at(-1)).toEqual({ type: "ringEnd" });
    delete (window as unknown as { chrome?: unknown }).chrome;
  });

  it("is shown but not heard in a window that leaves the sound to another (BUG-236)", () => {
    startRing.mockClear();
    speaks = false;
    const { rerender } = render(<IncomingCall callerName="Alice" video={false} onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByRole("alertdialog")).toBeTruthy();
    expect(startRing).not.toHaveBeenCalled();
    speaks = true;
    rerender(<IncomingCall callerName="Alice" video={false} onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(startRing).toHaveBeenCalledTimes(1);
  });

  it("shows a call group's call without ringing when I set it to Banner (T-767)", () => {
    startRing.mockClear();
    render(<IncomingCall callerName="Alice" video={false} onBehalfOf="Bob" quiet onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.onBehalfOf")).toBeTruthy();
    expect(startRing).not.toHaveBeenCalled();
    cleanup();
    render(<IncomingCall callerName="Alice" video={false} onBehalfOf="Bob" onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(startRing).toHaveBeenCalled();
  });

  it("rings forwarded calls with their own ringtone, and shows a large window when chosen (T-771)", () => {
    const before = useSession.getState().settings;
    try {
      useSession.setState({ settings: { ...before, ringtone: "rise", forwardedRingtone: "soft", incomingCallWindow: "large" } });
      startRing.mockClear();
      render(<IncomingCall callerName="Alice" video={false} onBehalfOf="Bob" onAccept={noop} onDecline={noop} onReply={noop} />);
      expect(startRing).toHaveBeenCalledWith("soft");
      expect(screen.getByRole("alertdialog").className).toContain("bc-call-incoming-large");
      cleanup();
      startRing.mockClear();
      render(<IncomingCall callerName="Alice" video={false} onAccept={noop} onDecline={noop} onReply={noop} />);
      expect(startRing).toHaveBeenCalledWith("rise");
    } finally {
      useSession.setState({ settings: before });
    }
  });

  it("shows the topic of a call transferred to me before I answer (T-784)", () => {
    render(<IncomingCall callerName="Ann" video={false} topic="Billing question" onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.contextTopicIs")).toBeTruthy();
  });

  it("beeps instead of ringing for a second call during a call, unless the beep is off (T-774)", () => {
    const before = useSession.getState().settings;
    try {
      startRing.mockClear(); startWaitingBeep.mockClear();
      render(<IncomingCall callerName="Ann" video={false} waiting onAccept={noop} onDecline={noop} onReply={noop} />);
      expect(startWaitingBeep).toHaveBeenCalledTimes(1);
      expect(startRing).not.toHaveBeenCalled();
      expect(screen.getByText("call.waitingEndsCurrent")).toBeTruthy();
      cleanup();
      useSession.setState({ settings: { ...before, callWaitingBeep: false } });
      startWaitingBeep.mockClear();
      render(<IncomingCall callerName="Ann" video={false} waiting onAccept={noop} onDecline={noop} onReply={noop} />);
      expect(startWaitingBeep).not.toHaveBeenCalled();
      expect(startRing).not.toHaveBeenCalled();
    } finally {
      useSession.setState({ settings: before });
    }
  });

  it("rings without a warning from someone not suspected", () => {
    render(<IncomingCall callerName="Ben" video={false} onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.queryByText("call.scamSuspected")).toBeNull();
  });

  it("asks to watch a screen shared from the chat, joined without the camera (T-481)", () => {
    const onAccept = vi.fn();
    render(<IncomingCall callerName="Ben" video={false} screenShare onAccept={onAccept} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.incomingScreen")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "call.acceptScreen" }));
    expect(onAccept).toHaveBeenCalledWith(false);
  });

  it("says scam suspected for someone of another organisation whose chat request looked like impersonation (T-330)", () => {
    render(<IncomingCall callerName="Acme IT" video={false} scamSuspected onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.getByText("call.scamSuspected")).toBeTruthy();
    expect(screen.getByRole("button", { name: "call.decline" })).toBeTruthy();
  });

  it("answers with Ctrl+Shift+A (video) or Ctrl+Shift+S (audio) and declines with Ctrl+Shift+D (T-389)", () => {
    const onAccept = vi.fn();
    const onDecline = vi.fn();
    const { rerender } = render(<IncomingCall callerName="Ben" video onAccept={onAccept} onDecline={onDecline} onReply={noop} />);
    fireEvent.keyDown(window, { code: "KeyA", ctrlKey: true, shiftKey: true });
    expect(onAccept).toHaveBeenLastCalledWith(true);
    fireEvent.keyDown(window, { code: "KeyS", ctrlKey: true, shiftKey: true });
    expect(onAccept).toHaveBeenLastCalledWith(false);
    fireEvent.keyDown(window, { code: "KeyD", ctrlKey: true, shiftKey: true });
    expect(onDecline).toHaveBeenCalledTimes(1);
    // An audio call has no video to answer with.
    onAccept.mockClear();
    rerender(<IncomingCall callerName="Ben" video={false} onAccept={onAccept} onDecline={onDecline} onReply={noop} />);
    fireEvent.keyDown(window, { code: "KeyA", ctrlKey: true, shiftKey: true });
    expect(onAccept).not.toHaveBeenCalled();
  });

  it("answers with Alt+Shift+A or Alt+Shift+S as in the web app, and names them on the buttons in a browser (T-433)", () => {
    const onAccept = vi.fn();
    const onDecline = vi.fn();
    render(<IncomingCall callerName="Ben" video onAccept={onAccept} onDecline={onDecline} onReply={noop} />);
    fireEvent.keyDown(window, { code: "KeyA", altKey: true, shiftKey: true });
    expect(onAccept).toHaveBeenLastCalledWith(true);
    fireEvent.keyDown(window, { code: "KeyS", altKey: true, shiftKey: true });
    expect(onAccept).toHaveBeenLastCalledWith(false);
    fireEvent.keyDown(window, { code: "KeyD", altKey: true, shiftKey: true }); // declining stays Ctrl+Shift+D
    fireEvent.keyDown(window, { code: "KeyA", ctrlKey: true, altKey: true, shiftKey: true });
    expect(onDecline).not.toHaveBeenCalled();
    expect(onAccept).toHaveBeenCalledTimes(2);
    expect(document.querySelector(".bc-call-accept")?.getAttribute("title")).toBe("Alt+Shift+A");
  });
});
