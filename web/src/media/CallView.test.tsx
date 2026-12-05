import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallConnection, CallSnapshot } from "./callConnection";

const people = vi.fn();
const invite = vi.fn((_callId: string, _userId: string) => Promise.resolve({}));
const lobby = vi.fn((_callId: string, _userIds: string[], _admit: boolean) => Promise.resolve({}));
vi.mock("../api/calls", async (original) => ({
  ...(await original<typeof import("../api/calls")>()),
  callsApi: { people: (q: string) => people(q), invite: (c: string, u: string) => invite(c, u),
    lobby: (c: string, u: string[], a: boolean) => lobby(c, u, a) },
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

  it("lets the organiser answer the lobby and keeps an attendee's locked microphone and sharing out of reach", () => {
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol" },
        { userId: "eve", response: 4, joinedAt: null, role: 2, displayName: "Eve" },
      ],
    };
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
    expect(screen.getByRole("complementary", { name: "Waiting to join (2)" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Let Carol in" }));
    expect(lobby).toHaveBeenCalledWith("call-1", ["carol"], true);
    fireEvent.click(screen.getByRole("button", { name: "Turn Eve away" }));
    expect(lobby).toHaveBeenCalledWith("call-1", ["eve"], false);
    fireEvent.click(screen.getByRole("button", { name: "Let everyone in" }));
    expect(lobby).toHaveBeenCalledWith("call-1", [], true);
    expect(screen.getByText("You're the organiser")).toBeTruthy();

    // An attendee without a microphone: no lobby list, the mic button is locked, no screen sharing.
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={2} permissions={2} onHangUp={() => undefined} />);
    expect(screen.queryByRole("complementary")).toBeNull();
    expect((screen.getByRole("button", { name: "Your microphone is turned off for this meeting" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.queryByRole("button", { name: "Share screen" })).toBeNull();
    expect(screen.getByText("You're an attendee")).toBeTruthy();
  });
});
