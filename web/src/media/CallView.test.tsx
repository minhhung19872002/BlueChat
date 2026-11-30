import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallConnection, CallSnapshot } from "./callConnection";

const people = vi.fn();
const invite = vi.fn((_callId: string, _userId: string) => Promise.resolve({}));
vi.mock("../api/calls", async (original) => ({
  ...(await original<typeof import("../api/calls")>()),
  callsApi: { people: (q: string) => people(q), invite: (c: string, u: string) => invite(c, u) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CallView } = await import("./CallView");

const snapshot: CallSnapshot = {
  state: "connected", participants: [{ id: "bob", name: "Bob" }], video: new Map(), audio: [], speaker: null, micOn: true,
  cameraOn: false, error: null, sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [],
};
const connection = { localStream: null, setHold: vi.fn(), setMic: vi.fn(), setCamera: vi.fn(() => Promise.resolve()), shareScreen: vi.fn(), stopSharing: vi.fn() } as unknown as CallConnection;

vi.mock("./ringtone", () => ({ startHoldTone: () => () => undefined, startRing: () => () => undefined }));

describe("call view", () => {
  it("holds and says when the others hold", () => {
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Hold" }));
    expect(connection.setHold).toHaveBeenCalledWith(true);
    rerender(<CallView snapshot={{ ...snapshot, held: ["bob"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("status").textContent).toBe("The call is on hold");
    rerender(<CallView snapshot={{ ...snapshot, onHold: true }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("button", { name: "Resume" })).toBeTruthy();
  });

  it("adds someone found in the organisation, not someone already in the call", async () => {
    people.mockResolvedValue([{ userId: "bob", displayName: "Bob", email: null }, { userId: "carol", displayName: "Carol", email: null }]);
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Add people" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Search people" }), { target: { value: "ca" } });
    await waitFor(() => expect(people).toHaveBeenCalledWith("ca"));
    expect(await screen.findByText("Carol")).toBeTruthy();
    expect(screen.queryAllByText("Bob").filter((e) => e.closest(".bc-call-add"))).toHaveLength(0);
    fireEvent.click(screen.getByRole("button", { name: "Add" }));
    await waitFor(() => expect(invite).toHaveBeenCalledWith("call-1", "carol"));
    expect(await screen.findByRole("button", { name: "Ringing…" })).toBeTruthy();
  });
});
