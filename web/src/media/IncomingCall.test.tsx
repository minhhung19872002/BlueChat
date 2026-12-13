import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { IncomingCall } from "./IncomingCall";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock("./ringtone", () => ({ startRing: () => () => undefined }));
afterEach(cleanup);

const noop = () => undefined;

describe("an incoming call", () => {
  it("rings without a warning from someone not suspected", () => {
    render(<IncomingCall callerName="Ben" video={false} onAccept={noop} onDecline={noop} onReply={noop} />);
    expect(screen.queryByText("call.scamSuspected")).toBeNull();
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
});
