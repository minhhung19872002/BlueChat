import { act, cleanup, fireEvent, render, waitFor } from "@testing-library/react";
import { useEffect } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
  onConnected: () => () => undefined,
}));
const call = { id: "call-1", conversationId: "town-hall", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: null, endedAt: null,
  participants: [{ userId: "me", response: 4, joinedAt: null, role: 2 }] };
const ticket = vi.fn();
const consentOf = vi.fn();
const started = vi.fn();
const mergeCalls = vi.fn((_id: string, _from: string) => Promise.resolve({}));
const getCall = vi.fn((id: string) => Promise.resolve({ ...call, id }));
const hungUp = vi.fn((_id: string, _closing?: boolean) => Promise.resolve());
const holdCall = vi.fn((_id: string, _on: boolean) => Promise.resolve());
const setE2eeKey = vi.fn((id: string, _key: string) => Promise.resolve({ ...call, id }));
let startedCall: Record<string, unknown> = call;
let joined: () => Promise<void> = () => new Promise(() => undefined);
vi.mock("../api/calls", async (original) => ({
  ...(await original<typeof import("../api/calls")>()),
  callsApi: { start: (...args: unknown[]) => { started(...args); return Promise.resolve(startedCall); }, setE2eeKey: (id: string, key: string) => setE2eeKey(id, key), ticket: (id: string, consent?: boolean, companion?: boolean) => (companion ? ticket(id, consent, companion) : ticket(id, consent)),
    consent: (id: string) => consentOf(id), hangUp: (id: string, closing?: boolean) => closing ? hungUp(id, true) : hungUp(id), hold: (id: string, on: boolean) => holdCall(id, on), merge: (id: string, from: string) => mergeCalls(id, from),
    get: (id: string) => getCall(id), reportQuality: () => Promise.resolve(), history: () => Promise.resolve([]),
    lobbyMessages: () => Promise.resolve([{ id: "l1", senderId: "o", senderName: "Olga", text: "Five more minutes.", sentAt: "2026-12-16T05:00:00Z" }]) },
}));
const joinedWith = vi.fn();
const connections: unknown[] = [];
const listeners = new Map<unknown, (snapshot: unknown) => void>();
vi.mock("./callConnection", () => ({
  VIDEO_TILES: 9,
  CallConnection: class {
    constructor() { connections.push(this); }
    subscribe(listener: (snapshot: unknown) => void) { listeners.set(this, listener); listener({ state: "connecting", participants: [], held: [], video: new Map() }); return () => undefined; }
    join(...args: unknown[]) { joinedWith(...args); return joined(); }
    setVideoLimits = vi.fn();
    shareScreen = vi.fn(() => Promise.resolve());
    leave() { return undefined; }
    setMic = vi.fn();
    setHold = vi.fn();
    useEndToEnd = vi.fn();
  },
}));
const shown: { audience?: number | null }[] = [];
const rang: string[] = [];
vi.mock("./IncomingCall", () => ({ IncomingCall: (props: { callerName: string; onAccept: (video: boolean) => void }) => { rang.push(props.callerName);
  return <><p>ringing {props.callerName}</p><button type="button" onClick={() => props.onAccept(false)}>answer {props.callerName}</button></>; } }));
let hangUpCall: (() => void) | undefined;
let switchCall: ((conversationId: string, parent: string | null) => void) | undefined;
const quiet: (boolean | undefined)[] = [];
vi.mock("./CallView", () => ({ CallView: (props: { noAudio?: boolean; call: { audience?: number | null }; onSwitch?: (conversationId: string, parent: string | null) => void; onHangUp?: () => void }) => {
  shown.push(props.call); quiet.push(props.noAudio); switchCall = props.onSwitch; hangUpCall = props.onHangUp; return null; } }));
afterEach(() => { cleanup(); startedCall = call; vi.clearAllMocks(); handlers.clear(); connections.length = 0; shown.length = 0; joined = () => new Promise(() => undefined); });

const { ApiError } = await import("../api/errors");
const { CallProvider, useCalls } = await import("./CallProvider");

function Starter() {
  const calls = useCalls();
  useEffect(() => { void calls.start("town-hall", false); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  return null;
}

describe("call provider", () => {
  it("asks me to join my open room instead of moving me when the organiser turned automatic moves off (T-713)", async () => {
    const { meetingsApi } = await import("../api/meetings");
    const state = { meetingId: "m1", mainConversationId: "town-hall", myRoomId: "r1", autoMove: false,
      rooms: [{ id: "r1", number: 1, name: "1", conversationId: "room-1", open: true, closesAt: null, people: [] }] };
    const breakouts = vi.spyOn(meetingsApi, "breakouts").mockResolvedValue(state);
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1" });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1), { timeout: 5000 });
    act(() => handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })));
    expect(await view.findByRole("alertdialog", { name: "Your breakout room is open" })).toBeTruthy();
    expect(started).toHaveBeenCalledTimes(1); // not moved
    fireEvent.click(view.getByRole("button", { name: "Join room" }));
    await waitFor(() => expect(started).toHaveBeenLastCalledWith("room-1", false, false), { timeout: 5000 });
    expect(view.queryByRole("alertdialog")).toBeNull();
    breakouts.mockRestore();
  });

  it("goes into a breakout room with camera and mic off, and back to the main meeting as I was (T-693)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1" });
    joined = () => Promise.resolve();
    render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1), { timeout: 5000 });
    expect((connections[0] as { setMic: ReturnType<typeof vi.fn> }).setMic).not.toHaveBeenCalled();
    await act(async () => { switchCall!("room-1", "m1"); });
    await waitFor(() => expect(connections).toHaveLength(2), { timeout: 5000 });
    expect(started).toHaveBeenLastCalledWith("room-1", false, false);
    await waitFor(() => expect((connections[1] as { setMic: ReturnType<typeof vi.fn> }).setMic).toHaveBeenCalledWith(false), { timeout: 5000 });
    await act(async () => { switchCall!("town-hall", null); });
    await waitFor(() => expect(connections).toHaveLength(3), { timeout: 5000 });
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect((connections[2] as { setMic: ReturnType<typeof vi.fn> }).setMic).not.toHaveBeenCalled();
  });

  it("comes back to the main meeting without asking about another device, with the camera as it was (BUG-225)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1" });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1), { timeout: 5000 });
    const report = (n: number, cameraOn: boolean) => act(() => listeners.get(connections[n])!({ state: "connected", participants: [], held: [], video: new Map(), cameraOn }));
    report(0, true);
    startedCall = { ...call, id: "call-room", conversationId: "room-1" };
    await act(async () => { switchCall!("room-1", "m1"); });
    await waitFor(() => expect(connections).toHaveLength(2), { timeout: 5000 });
    report(1, false);
    // The server still counts the connection just closed.
    startedCall = call;
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1", elsewhere: true });
    await act(async () => { switchCall!("town-hall", null); });
    await waitFor(() => expect(connections).toHaveLength(3), { timeout: 5000 });
    expect(view.queryByRole("dialog")).toBeNull();
    expect(started.mock.lastCall?.[1]).toBe(true);
  });

  it("joins once when let in from the lobby, however many changes say so before the room opens (BUG-126)", async () => {
    ticket.mockRejectedValueOnce(new ApiError(409, "call_in_lobby", "Conflict"))
      .mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16, meetingId: "m1" });
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(ticket).toHaveBeenCalledTimes(1));
    // T-711: the organisers write to the lobby; the pane opens by itself, read only.
    expect(await view.findByRole("button", { name: "Lobby chat" })).toBeTruthy();
    act(() => handlers.forEach((h) => h({ type: "call.lobbyMessage", payload: { callId: "call-1", message: { id: "l1" } } })));
    expect(await view.findByText("Five more minutes.")).toBeTruthy();
    expect(view.queryByRole("textbox", { name: "Message the lobby" })).toBeNull();
    // Let in, then at once another change of the room (someone else let in) that still shows me let in.
    const admitted = { ...call, participants: [{ userId: "me", response: 5, joinedAt: null, role: 2 }] };
    act(() => {
      handlers.forEach((h) => h({ type: "call.changed", payload: { call: admitted, callerName: "" } }));
      handlers.forEach((h) => h({ type: "call.changed", payload: { call: { ...admitted, participants: [...admitted.participants, { userId: "d", response: 5, joinedAt: null, role: 2 }] },
        callerName: "" } }));
    });
    await waitFor(() => expect(connections).toHaveLength(1));
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(ticket).toHaveBeenCalledTimes(2);
    expect(connections).toHaveLength(1);
  });

  it("holds my call to answer another, lists it on the left and swaps back with Resume (T-785)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    const second = { ...call, id: "call-2", conversationId: "ann", startedBy: "ann", participants: [{ userId: "ann", response: 1, joinedAt: null, role: null, displayName: "Ann" },
      { userId: "me", response: 0, joinedAt: null, role: null }] };
    act(() => handlers.forEach((h) => h({ type: "call.ringing", payload: { call: second, callerName: "Ann" } })));
    fireEvent.click(await view.findByRole("button", { name: "answer Ann" }));
    await waitFor(() => expect(connections).toHaveLength(2));
    const [first, next] = connections as { setHold: ReturnType<typeof vi.fn> }[];
    expect(first!.setHold).toHaveBeenCalledWith(true);
    expect(holdCall).toHaveBeenCalledWith("call-1", true);
    const list = await view.findByRole("complementary", { name: "Calls on hold" });
    fireEvent.click(list.querySelector("button.bc-call-accept")!);
    expect(first!.setHold).toHaveBeenLastCalledWith(false);
    expect(next!.setHold).toHaveBeenCalledWith(true);
    expect(holdCall).toHaveBeenCalledWith("call-2", true);
    expect(view.getByRole("complementary", { name: "Calls on hold" }).textContent).toContain("Ann");
    // "Call merge" (T-786): Ann's call joins the one I am in; it leaves the list.
    fireEvent.click(view.getByRole("button", { name: "Merge the call with Ann into this call" }));
    await waitFor(() => expect(view.queryByRole("complementary", { name: "Calls on hold" })).toBeNull());
    expect(mergeCalls).toHaveBeenCalledWith("call-1", "call-2");
  });

  it("tells the server when I hang up a call, so it is over for the other one too, but not when I leave a meeting (BUG-197)", async () => {
    joined = () => Promise.resolve();
    for (const meetingId of [null, "m1"]) {
      hangUpCall = undefined;
      ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: null, permissions: 7, meetingId });
      const view = render(<CallProvider me="me"><Starter /></CallProvider>);
      await waitFor(() => expect(hangUpCall).toBeTruthy(), { timeout: 5000 });
      act(() => hangUpCall!());
      expect(hungUp.mock.calls).toEqual([["call-1"]]);
      view.unmount();
    }
  });

  it("asks before the page closes during a call, and hangs up when it closes all the same (BUG-235)", async () => {
    joined = () => Promise.resolve();
    const closes = () => !window.dispatchEvent(new Event("beforeunload", { cancelable: true }));
    expect(closes()).toBe(false);
    for (const meetingId of [null, "m1"]) {
      hangUpCall = undefined;
      hungUp.mockClear();
      ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: null, permissions: 7, meetingId });
      const view = render(<CallProvider me="me"><Starter /></CallProvider>);
      await waitFor(() => expect(hangUpCall).toBeTruthy(), { timeout: 5000 });
      expect(closes()).toBe(true);
      act(() => { window.dispatchEvent(new Event("pagehide")); });
      expect(hungUp.mock.calls).toEqual(meetingId ? [] : [["call-1", true]]);
      act(() => hangUpCall!());
      expect(closes()).toBe(false);
      view.unmount();
    }
  });

  it("puts the call I am in on hold to start a new one (T-787)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    let api: ReturnType<typeof useCalls> | undefined;
    function Grab() { api = useCalls(); return null; }
    const view = render(<CallProvider me="me"><Starter /><Grab /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    expect(api!.current).toBe("town-hall");
    started.mockClear();
    const callsModule = await import("../api/calls");
    const startSpy = vi.spyOn(callsModule.callsApi, "start").mockResolvedValueOnce({ ...call, id: "call-3", conversationId: "dan" } as never);
    await act(async () => { await api!.start("dan", false); });
    await waitFor(() => expect(connections).toHaveLength(2));
    expect((connections[0] as { setHold: ReturnType<typeof vi.fn> }).setHold).toHaveBeenCalledWith(true);
    expect(view.getByRole("complementary", { name: "Calls on hold" })).toBeTruthy();
    startSpy.mockRestore();
  });

  it("holds the meeting I am in to place a call, names it, offers no merge, and takes it up again (T-926)", async () => {
    const { meetingsApi } = await import("../api/meetings");
    const get = vi.spyOn(meetingsApi, "get").mockResolvedValue({ title: "Weekly plan" } as never);
    const breakouts = vi.spyOn(meetingsApi, "breakouts").mockResolvedValue({ meetingId: "m1", mainConversationId: "town-hall", myRoomId: "r1", autoMove: true,
      rooms: [{ id: "r1", number: 1, name: "1", conversationId: "room-1", open: true, closesAt: null, people: [] }] });
    ticket.mockResolvedValueOnce({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16, meetingId: "m1" })
      .mockResolvedValue({ callId: "call-3", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    let api: ReturnType<typeof useCalls> | undefined;
    function Grab() { api = useCalls(); return null; }
    const view = render(<CallProvider me="me"><Starter /><Grab /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    const callsModule = await import("../api/calls");
    const startSpy = vi.spyOn(callsModule.callsApi, "start").mockResolvedValue({ ...call, id: "call-3", conversationId: "dan" } as never);
    await act(async () => { await api!.start("dan", false); });
    await waitFor(() => expect(connections).toHaveLength(2));
    expect(await view.findByText("On hold: Weekly plan")).toBeTruthy();
    expect(view.queryByRole("button", { name: /^Merge/ })).toBeNull();
    // Rooms of the meeting I hold open: I stay in the call I am in.
    await act(async () => { handlers.forEach((h) => h({ type: "meeting.breakout", payload: { meetingId: "m1" } })); });
    expect(breakouts).not.toHaveBeenCalled();
    expect(api!.current).toBe("dan");
    // Back in the meeting: now I am told where I belong.
    breakouts.mockResolvedValue({ meetingId: "m1", mainConversationId: "town-hall", myRoomId: null, autoMove: true, rooms: [] });
    fireEvent.click(view.getByRole("button", { name: "Resume" }));
    await waitFor(() => expect(breakouts).toHaveBeenCalledWith("m1"));
    expect(api!.current).toBe("town-hall");
    expect(startSpy).toHaveBeenCalledTimes(1);
    startSpy.mockRestore(); get.mockRestore(); breakouts.mockRestore();
  });

  it("takes a call I hold off the list when its connection closes, and rings nobody for a fifth call (T-926)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    let api: ReturnType<typeof useCalls> | undefined;
    function Grab() { api = useCalls(); return null; }
    const view = render(<CallProvider me="me"><Starter /><Grab /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    const callsModule = await import("../api/calls");
    const startSpy = vi.spyOn(callsModule.callsApi, "start").mockImplementation((id: string) => Promise.resolve({ ...call, id: `call-${id}`, conversationId: id } as never));
    for (const [at, id] of ["b", "c", "d"].entries()) {
      await act(async () => { await api!.start(id, false); });
      await waitFor(() => expect(connections).toHaveLength(at + 2));
    }
    await act(async () => { await api!.start("e", false); });
    expect(startSpy).toHaveBeenCalledTimes(3);
    expect(view.getByText(/You can hold up to three calls/)).toBeTruthy();
    act(() => listeners.get(connections[0])!({ state: "closed", participants: [], held: [], video: new Map() }));
    expect(view.getAllByRole("button", { name: "Resume" })).toHaveLength(2);
    startSpy.mockRestore();
  });

  it("holds at most three calls: a fourth call is not taken (T-788)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    for (const n of [2, 3, 4, 5]) {
      const next = { ...call, id: `call-${n}`, conversationId: `c${n}`, startedBy: `p${n}`, participants: [{ userId: `p${n}`, response: 1, joinedAt: null, role: null,
        displayName: `P${n}` }, { userId: "me", response: 0, joinedAt: null, role: null }] };
      act(() => handlers.forEach((h) => h({ type: "call.ringing", payload: { call: next, callerName: `P${n}` } })));
      fireEvent.click(await view.findByRole("button", { name: `answer P${n}` }));
      if (n < 5) await waitFor(() => expect(connections).toHaveLength(n));
    }
    expect(connections).toHaveLength(4);
    expect(await view.findByText("You can hold up to three calls at a time. End one to take another call.")).toBeTruthy();
  });

  it("moves me to the call mine was merged into (T-786)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    const leave = vi.spyOn(connections[0] as { leave: () => void }, "leave");
    ticket.mockResolvedValue({ callId: "call-9", participant: "p-me2", signalUrl: "wss://node/ws", ticket: "t2", role: 2, permissions: 16 });
    act(() => handlers.forEach((h) => h({ type: "call.changed", payload: { call: { ...call, participants: [{ userId: "me", response: 1, joinedAt: null, role: 2 }],
      mergedInto: "call-9" }, callerName: "" } })));
    expect(leave).toHaveBeenCalled();
    await waitFor(() => expect(connections).toHaveLength(2));
    expect(getCall).toHaveBeenCalledWith("call-9");
    expect(ticket).toHaveBeenLastCalledWith("call-9", false);
  });

  it("leaves my held call once a delegate resumed it for me, and says who (T-541)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16 });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(connections).toHaveLength(1));
    const leave = vi.spyOn(connections[0] as { leave: () => void }, "leave");
    const taken = { ...call, participants: [{ userId: "me", response: 1, joinedAt: null, role: 2, handedOverToName: "Cara" }] };
    act(() => handlers.forEach((h) => h({ type: "call.changed", payload: { call: taken, callerName: "" } })));
    expect(leave).toHaveBeenCalled();
    expect((await view.findByRole("alert")).textContent).toContain("Cara picked up this call for you.");
  });

  it("shows the meeting's consent message and joins only once I agree (T-494)", async () => {
    ticket.mockRejectedValueOnce(new ApiError(403, "meeting_consent_required", "Forbidden"))
      .mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16, meetingId: "m1" });
    consentOf.mockResolvedValue({ required: true, message: "This meeting may be recorded for compliance." });
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    const dialog = await view.findByRole("dialog", { name: "Before you join" });
    expect(dialog.textContent).toContain("This meeting may be recorded for compliance.");
    expect(connections).toHaveLength(0);
    fireEvent.click(view.getByRole("button", { name: "Agree and join" }));
    await waitFor(() => expect(connections).toHaveLength(1));
    expect(ticket).toHaveBeenLastCalledWith("call-1", true);
    expect(view.queryByRole("dialog", { name: "Before you join" })).toBeNull();
  });

  it("shows the organisation's own title and opens the links in its message (T-1045)", async () => {
    ticket.mockRejectedValueOnce(new ApiError(403, "meeting_consent_required", "Forbidden"));
    consentOf.mockResolvedValue({ required: true, title: "Acme meeting terms", message: "Read the [privacy statement](https://acme.test/privacy), not [this](javascript:alert)." });
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    const dialog = await view.findByRole("dialog", { name: "Acme meeting terms" });
    const link = view.getByRole("link", { name: "privacy statement" });
    expect([link.getAttribute("href"), link.getAttribute("rel"), link.getAttribute("target")]).toEqual(["https://acme.test/privacy", "noopener noreferrer", "_blank"]);
    expect(view.getAllByRole("link")).toHaveLength(1);
    expect(dialog.textContent).toContain("Read the privacy statement, not [this](javascript:alert).");
  });

  it("asks whether to move the meeting here or add this device when I am in it elsewhere, and adds it muted (T-718)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1", elsewhere: true });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    await view.findByRole("dialog", { name: "You're in this meeting on another device" });
    expect(connections).toHaveLength(0);
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-phone", signalUrl: "wss://node/ws", ticket: "t2", role: 2, permissions: 7, meetingId: "m1" });
    fireEvent.click(view.getByRole("button", { name: "Add this device" }));
    await waitFor(() => expect(connections).toHaveLength(1));
    expect(ticket).toHaveBeenLastCalledWith("call-1", false, true);
    await waitFor(() => expect((connections[0] as { setMic: ReturnType<typeof vi.fn> }).setMic).toHaveBeenCalledWith(false));
  });

  it("transfers the meeting here when I choose so (T-718)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1", elsewhere: true });
    joined = () => Promise.resolve();
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    fireEvent.click(await view.findByRole("button", { name: "Transfer to this device" }));
    await waitFor(() => expect(connections).toHaveLength(1));
    expect(ticket).toHaveBeenCalledTimes(2);
    expect(ticket).toHaveBeenLastCalledWith("call-1", false);
  });

  it("does not join when I do not agree (T-494)", async () => {
    ticket.mockRejectedValueOnce(new ApiError(403, "meeting_consent_required", "Forbidden"));
    consentOf.mockResolvedValue({ required: true, message: null });
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    expect((await view.findByRole("dialog", { name: "Before you join" })).textContent).toContain("By joining, you agree");
    fireEvent.click(view.getByRole("button", { name: "Don't join" }));
    expect(view.queryByRole("dialog")).toBeNull();
    expect(ticket).toHaveBeenCalledTimes(1);
    expect(connections).toHaveLength(0);
  });

  it("says so when the meeting turns away whoever cannot bypass its lobby (T-370)", async () => {
    ticket.mockRejectedValueOnce(new ApiError(403, "meeting_lobby_closed", "Forbidden"));
    const view = render(<CallProvider me="me"><Starter /></CallProvider>);
    expect((await view.findByRole("alert")).textContent).toContain("This meeting doesn't let people wait in the lobby.");
    expect(connections).toHaveLength(0);
  });

  it("keeps the room's changes that came while its ticket was being fetched: the count of watchers is not left behind (BUG-128)", async () => {
    let release: (value: unknown) => void = () => undefined;
    ticket.mockImplementation(() => new Promise((resolve) => { release = resolve; }));
    render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(ticket).toHaveBeenCalledTimes(1));
    // While my ticket is on its way another attendee comes in: the room now has two watching.
    act(() => handlers.forEach((h) => h({ type: "call.changed", payload: { call: { ...call, audience: 2 }, callerName: "" } })));
    await act(async () => { release({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 16, meetingId: "m1" }); });
    await waitFor(() => expect(shown.length).toBeGreaterThan(0));
    expect(shown.at(-1)?.audience).toBe(2);
  });

  it("rings for a call of another organisation and stops once my stand-in there answered elsewhere (T-239)", async () => {
    const far = { ...call, id: "call-far", startedBy: "ann-there", participants: [{ userId: "ann-there", response: 1, joinedAt: null, role: null },
      { userId: "me-there", response: 0, joinedAt: null, role: null }] };
    const view = render(<CallProvider me="me"><p>app</p></CallProvider>);
    act(() => handlers.forEach((h) => h({ type: "call.ringing", payload: { call: far, callerName: "Ann", hostId: "north", meId: "me-there" } })));
    expect(await view.findByText("ringing Ann")).toBeTruthy();
    const answered = { ...far, participants: [far.participants[0], { userId: "me-there", response: 1, joinedAt: null, role: null }] };
    act(() => handlers.forEach((h) => h({ type: "call.changed", payload: { call: answered, callerName: "Ann", hostId: "north", meId: "me-there" } })));
    await waitFor(() => expect(view.queryByText("ringing Ann")).toBeNull());
  });

  it("shares my screen from a chat: the screen is picked first, then a voice call starts and the screen goes out (T-477)", async () => {
    const stop = vi.fn();
    const screen = { getTracks: () => [{ stop }] } as unknown as MediaStream;
    const pick = vi.fn().mockResolvedValueOnce(screen).mockRejectedValueOnce(new DOMException("closed", "NotAllowedError"));
    Object.defineProperty(navigator, "mediaDevices", { value: { getDisplayMedia: pick }, configurable: true });
    joined = () => Promise.resolve();
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 1 | 2 | 4 | 16, meetingId: null });
    let share: (id: string) => Promise<void> = async () => undefined;
    function Sharer() { share = useCalls().startSharing; return null; }
    render(<CallProvider me="me"><Sharer /></CallProvider>);
    await act(async () => { await share("chat-1"); });
    expect(pick).toHaveBeenCalledTimes(1);
    // The call says it is a screen share, so the others are asked to watch it (T-481).
    expect(started).toHaveBeenCalledWith("chat-1", false, true);
    const connection = connections[0] as { shareScreen: ReturnType<typeof vi.fn> };
    await waitFor(() => expect(connection.shareScreen).toHaveBeenCalledWith(screen));
    // A muted call, as Microsoft's "Share your screen in a chat" describes.
    expect((connections[0] as { setMic: ReturnType<typeof vi.fn> }).setMic).toHaveBeenCalledWith(false);
    expect(stop).not.toHaveBeenCalled();
  });

  it("encrypts an end-to-end call: my key pair goes to the connection, my public key to the API, theirs into the session (T-790)", async () => {
    const { E2eeSession } = await import("./e2ee");
    const bob = await E2eeSession.create("call-1");
    startedCall = { ...call, endToEnd: true, participants: [{ userId: "me", response: 1, joinedAt: null }, { userId: "bob", response: 1, joinedAt: null }] };
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: null });
    joined = () => Promise.resolve();
    render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(setE2eeKey).toHaveBeenCalled(), { timeout: 5000 });
    const session = (connections[0] as { useEndToEnd: ReturnType<typeof vi.fn> }).useEndToEnd.mock.calls[0]![0] as Awaited<ReturnType<typeof E2eeSession.create>>;
    expect(setE2eeKey).toHaveBeenCalledWith("call-1", session.publicKey);
    expect(session.code).toBeNull();
    // Bob's key arrives with the call's change: both now share a key and the same code.
    act(() => handlers.forEach((h) => h({ type: "call.changed", payload: { call: { ...startedCall,
      participants: [{ userId: "me", response: 1, joinedAt: null, e2eeKey: session.publicKey }, { userId: "bob", response: 1, joinedAt: null, e2eeKey: bob.publicKey }] } } })));
    await waitFor(() => expect(session.code).not.toBeNull());
    await bob.setPeer(session.publicKey);
    expect(session.code).toBe(bob.code);
  });

  it("starts nothing when the person closes the screen picker (T-477)", async () => {
    Object.defineProperty(navigator, "mediaDevices", { value: { getDisplayMedia: vi.fn().mockRejectedValue(new DOMException("closed", "NotAllowedError")) },
      configurable: true });
    let share: (id: string) => Promise<void> = async () => undefined;
    function Sharer() { share = useCalls().startSharing; return null; }
    render(<CallProvider me="me"><Sharer /></CallProvider>);
    await act(async () => { await share("chat-1"); });
    expect(started).not.toHaveBeenCalled();
    expect(connections).toHaveLength(0);
  });

  it("asks for no microphone where the meeting gives me none (BUG-335)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 0, meetingId: "m1" });
    joined = () => Promise.resolve();
    render(<CallProvider me="me"><Starter /></CallProvider>);
    await waitFor(() => expect(joinedWith).toHaveBeenCalled(), { timeout: 5000 });
    expect(joinedWith).toHaveBeenCalledWith("wss://node/ws", "t", undefined, false);
  });

  it("keeps \"Don't use audio\" when I move to a breakout room: nothing is asked for, no sound (BUG-335)", async () => {
    ticket.mockResolvedValue({ callId: "call-1", participant: "p-me", signalUrl: "wss://node/ws", ticket: "t", role: 2, permissions: 7, meetingId: "m1" });
    joined = () => Promise.resolve();
    vi.stubGlobal("MediaStream", class { getTracks() { return []; } getAudioTracks() { return []; } getVideoTracks() { return []; } });
    function Quietly() {
      const calls = useCalls();
      return <button type="button" onClick={() => calls.prepare("town-hall", "Weekly")}>prepare</button>;
    }
    const view = render(<CallProvider me="me"><Quietly /></CallProvider>);
    fireEvent.click(view.getByRole("button", { name: "prepare" }));
    fireEvent.click(await view.findByLabelText("Don't use audio"));
    const enter = view.getByRole("button", { name: "Join now" }) as HTMLButtonElement;
    await waitFor(() => expect(enter.disabled).toBe(false));
    fireEvent.click(enter);
    await waitFor(() => expect(joinedWith).toHaveBeenCalledTimes(1), { timeout: 5000 });
    await act(async () => { switchCall!("room-1", "m1"); });
    await waitFor(() => expect(joinedWith).toHaveBeenCalledTimes(2), { timeout: 5000 });
    expect(joinedWith).toHaveBeenLastCalledWith("wss://node/ws", "t", undefined, false);
    expect(quiet.at(-1)).toBe(true);
    vi.unstubAllGlobals();
  });
});
