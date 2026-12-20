import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallInfo } from "../api/calls";

const recordingConsent = vi.fn((_id: string, _consent: boolean) => Promise.resolve({}));
vi.mock("../api/calls", () => ({ callsApi: { recordingConsent: (id: string, consent: boolean) => recordingConsent(id, consent) } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { useRecordingConsent } = await import("./RecordingConsent");

function Unmute({ call, action }: { call: CallInfo; action: () => void }) {
  const consent = useRecordingConsent(call, "me", 0);
  return <>{consent.prompt}<button type="button" onClick={() => consent.ask(action)}>Unmute</button></>;
}

const recorded = (consentNeeded: boolean) => ({ id: "c1", consentRequired: true, participants: [{ userId: "me", response: 2, joinedAt: null, consentNeeded }] }) as unknown as CallInfo;

describe("explicit recording consent (T-768)", () => {
  it("asks before unmuting, and unmutes once I said yes", async () => {
    const action = vi.fn();
    const { rerender } = render(<Unmute call={recorded(true)} action={action} />);
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    expect(await screen.findByText("This meeting is being recorded")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Yes" }));
    expect(recordingConsent).toHaveBeenCalledWith("c1", true);
    expect(action).not.toHaveBeenCalled();
    rerender(<Unmute call={recorded(false)} action={action} />);
    await waitFor(() => expect(action).toHaveBeenCalledTimes(1));
  });

  it("stays view-only on no, and does not ask when consent is not needed", async () => {
    const action = vi.fn();
    render(<Unmute call={recorded(true)} action={action} />);
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    fireEvent.click(await screen.findByRole("button", { name: "No" }));
    expect(recordingConsent).toHaveBeenCalledWith("c1", false);
    expect(action).not.toHaveBeenCalled();
    cleanup();
    render(<Unmute call={recorded(false)} action={action} />);
    fireEvent.click(screen.getByRole("button", { name: "Unmute" }));
    expect(action).toHaveBeenCalledTimes(1);
  });
});
