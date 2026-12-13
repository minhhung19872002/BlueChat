import { cleanup, render, screen } from "@testing-library/react";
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
});
