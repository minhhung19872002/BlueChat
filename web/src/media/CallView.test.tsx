import { useLayoutEffect } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { UNDER_MORE } from "./ArrangedControls";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { CallConnection, CallSnapshot } from "./callConnection";

const heard = vi.hoisted(() => new Set<(event: { type: string; payload: unknown }) => void>());
vi.mock("../realtime/gateway", async (original) => ({ ...(await original<typeof import("../realtime/gateway")>()),
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { heard.add(handler); return () => heard.delete(handler); } }));
const people = vi.fn();
const transferSuggestions = vi.fn(() => Promise.resolve([] as { userId: string; displayName: string }[]));
const direct = vi.fn((userId: string) => Promise.resolve({ id: `chat-${userId}` }));
const startCall = vi.hoisted(() => vi.fn());
vi.mock("./CallProvider", () => ({ useCalls: () => ({ start: (id: string, video: boolean) => startCall(id, video) }) }));
const invite = vi.fn((_callId: string, _userId: string) => Promise.resolve({}));
const lobby = vi.fn((_callId: string, _userIds: string[], _admit: boolean) => Promise.resolve({}));
const moderate = vi.fn((_callId: string, _action: string, _userIds?: string[]) => Promise.resolve({}));
const setRole = vi.fn((_callId: string, _userId: string, _role: number) => Promise.resolve({}));
const end = vi.fn((_callId: string) => Promise.resolve({}));
const setRecording = vi.fn((_callId: string, _on: boolean, _audioOnly?: boolean): Promise<unknown> => Promise.resolve({}));
const park = vi.fn((_callId: string) => Promise.resolve({ code: "123456" }));
const transfer = vi.fn((_callId: string, _userId: string, _ringBack?: boolean, _toVoicemail?: boolean, _context?: object) => Promise.resolve({}));
const callContext = vi.fn((_callId: string) => Promise.resolve({ topic: "Billing question", summary: "Invoice 42 was charged twice.", from: "bob", fromName: "Bob" }));
const setDelegatesLocked = vi.fn((_callId: string, _locked: boolean) => Promise.resolve({}));
const notBot = vi.fn((_callId: string, _userId: string) => Promise.resolve({}));
const makeInterpreter = vi.fn((_callId: string, _userId: string, _from: string, _to: string) => Promise.resolve({}));
const makeAttendee = vi.fn((_callId: string, _userId: string) => Promise.resolve({}));
const setInterpreting = vi.fn((_callId: string, _language: string) => Promise.resolve({}));
const setName = vi.fn((_callId: string, _name: string) => Promise.resolve({}));
vi.mock("../api/calls", async (original) => ({
  ...(await original<typeof import("../api/calls")>()),
  callsApi: { hold: () => Promise.resolve({}), lobbyMessages: () => Promise.resolve([]), sendLobbyMessage: () => Promise.resolve({}), people: (q: string) => people(q), invite: (c: string, u: string) => invite(c, u),
    lobby: (c: string, u: string[], a: boolean) => lobby(c, u, a), moderate: (c: string, a: string, u?: string[]) => moderate(c, a, u),
    setRole: (c: string, u: string, r: number) => setRole(c, u, r), end: (c: string) => end(c),
    setRecording: (c: string, on: boolean, audioOnly?: boolean) => setRecording(c, on, audioOnly), notBot: (c: string, u: string) => notBot(c, u),
    setDelegatesLocked: (c: string, l: boolean) => setDelegatesLocked(c, l), park: (c: string) => park(c), transfer: (c: string, u: string, r?: boolean, v?: boolean, x?: object) => transfer(c, u, r, v, x),
    transferSuggestions: () => transferSuggestions(), direct: (u: string) => direct(u),
    context: (c: string) => callContext(c),
    makeInterpreter: (c: string, u: string, f: string, t: string) => makeInterpreter(c, u, f, t), makeAttendee: (c: string, u: string) => makeAttendee(c, u),
    setInterpreting: (c: string, l: string) => setInterpreting(c, l), setName: (c: string, n: string) => setName(c, n) },
}));
const getOptions = vi.fn((_id: string): Promise<{ productionControl?: string; attendeeView?: string; producerIds: string[] }> => Promise.resolve({ producerIds: [] }));
const getMeeting = vi.fn((_id: string): Promise<{ type: number; eventStartedAt: string | null; invitees?: unknown[] }> => Promise.resolve({ type: 0, eventStartedAt: null }));
vi.mock("../api/meetings", async (original) => {
  const real = await original<typeof import("../api/meetings")>();
  return { ...real, meetingsApi: { ...real.meetingsApi, get: (id: string) => getMeeting(id), options: (id: string) => getOptions(id),
    attendanceCsv: (callId: string) => attendanceCsv(callId),
    setOptions: (id: string, o: unknown) => setOptions(id, o) } };
});
const setOptions = vi.fn((_id: string, o: unknown) => Promise.resolve(o));
const attendanceCsv = vi.fn((_callId: string) => Promise.resolve({ blob: new Blob(["Name\n"]), name: "attendance.csv" }));
const startTownHall = vi.fn((_id: string) => Promise.resolve({}));
const restartTownHall = vi.fn((_id: string) => Promise.resolve({}));
const { townHallPolls, rewindIndex } = vi.hoisted(() => ({ townHallPolls: vi.fn(async (): Promise<object[]> => []), rewindIndex: vi.fn() }));
vi.mock("../api/rewind", () => ({ rewindApi: { index: () => rewindIndex(), part: () => new Promise(() => undefined) } }));
vi.mock("../api/townhalls", () => ({ townHallsApi: { polls: () => townHallPolls(), start: (id: string) => startTownHall(id), restart: (id: string) => restartTownHall(id) } }));
// Every control on the bar, as someone may arrange it: these tests are about what the controls do (where they are: ArrangedControls.test.tsx).
beforeEach(() => localStorage.setItem("bc.call.controls", JSON.stringify({ order: ["share"], unpinned: [], pinned: UNDER_MORE })));
afterEach(() => { cleanup(); vi.clearAllMocks(); localStorage.removeItem("bc.call.perPage"); });

const { CallView, HAND_LOWER_MS } = await import("./CallView");

const snapshot: CallSnapshot = {
  state: "connected", participants: [{ id: "bob", name: "Bob" }], video: new Map(), audio: [], speaker: null, micOn: true,
  cameraOn: false, error: null, sharing: [], sharingScreen: false, sharingSound: false, onHold: false, held: [],
  permissions: null, mutedByOthers: false, closedReason: null, hands: [], reactions: [], states: {}, spotlights: [], annotation: null, marks: [], onScreen: null, quality: null, talkingWhileMuted: false, deviceProblem: null, recording: false,
};
const connection = { localStream: null, setHold: vi.fn(), setMic: vi.fn(), setCamera: vi.fn(() => Promise.resolve()), shareScreen: vi.fn(), stopSharing: vi.fn(() => Promise.resolve()), setShareSound: vi.fn(), pauseSharing: vi.fn(() => Promise.resolve()),
  setHand: vi.fn(), lowerHands: vi.fn(), react: vi.fn(), selfId: "me", setView: vi.fn(), setSpotlight: vi.fn(), stopSpotlights: vi.fn(), setOnScreen: vi.fn(), setStageLayout: vi.fn(), setBesideContent: vi.fn(), setBesideLayout: vi.fn(), leaveEverywhere: vi.fn(), turnOnRtt: vi.fn(), comment: vi.fn(() => true), typeRtt: vi.fn() } as unknown as CallConnection;

const reportCall = vi.fn((_callId: string, _reason: string, _note: string) => Promise.resolve({}));
vi.mock("../api/messageReports", async (original) => ({ ...(await original<object>()),
  messageReportsApi: { reportCall: (c: string, r: string, n: string) => reportCall(c, r, n) } }));
const holdTone = vi.hoisted(() => vi.fn(() => () => undefined));
vi.mock("./ringtone", () => ({ startHoldTone: () => holdTone(), startRing: () => () => undefined }));
const chime = vi.hoisted(() => vi.fn());
vi.mock("../notify/chime", async (original) => ({ ...(await original<object>()), playChime: (name: string) => chime(name) }));

describe("call view", () => {
  it("shows two shared screens side by side, one of them alone when I choose, and says who ended my sharing (T-959)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const setView = vi.fn(), dismissShareTaken = vi.fn();
    const meeting = { ...connection, setView, dismissShareTaken } as unknown as CallConnection;
    const two: CallSnapshot = { ...snapshot, participants: [{ id: "lan", name: "Lan" }, { id: "minh", name: "Minh" }], sharing: ["lan", "minh"],
      video: new Map([["screen:lan", {} as MediaStreamTrack], ["screen:minh", {} as MediaStreamTrack]]) };
    const view = (shown: CallSnapshot) => <CallView snapshot={shown} connection={meeting} callId="call-1" onHangUp={() => undefined} />;
    const { rerender } = render(view(two));
    expect(screen.getAllByText(/'s screen$/).map((name) => name.textContent)).toEqual(["Lan's screen", "Minh's screen"]);
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["lan", "minh"] });
    fireEvent.click(screen.getAllByRole("button", { name: "Show only this screen" })[1]!);
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["minh"] });
    expect(screen.queryByText("Lan's screen")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Show both screens" }));
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["lan", "minh"] });
    // The one shown alone ends: the other takes its place.
    fireEvent.click(screen.getAllByRole("button", { name: "Show only this screen" })[1]!);
    rerender(view({ ...two, sharing: ["lan"], shareTakenBy: "minh" }));
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["lan"] });
    fireEvent.click(within(screen.getByText("Minh started sharing, so your sharing ended.").parentElement!).getByRole("button"));
    expect(dismissShareTaken).toHaveBeenCalled();
  });

  it("shows up to four people in the smaller window with Show more people, the speaker first, and remembers it (T-696)", () => {
    localStorage.removeItem("bc.call.miniMore");
    const many = { ...snapshot, speaker: "eve", participants: ["ann", "bob", "cat", "dan", "eve"].map((id) => ({ id, name: id.toUpperCase() })) };
    const { container, unmount } = render(<CallView snapshot={many} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Minimize meeting" }));
    expect(container.querySelectorAll(".bc-call-mini-stage figcaption")).toHaveLength(1);
    const more = within(screen.getByRole("toolbar", { name: "Meeting" })).getByRole("button", { name: "Show more people" });
    fireEvent.click(more);
    expect(more.getAttribute("aria-pressed")).toBe("true");
    expect([...container.querySelectorAll(".bc-call-mini-people figcaption")].map((c) => c.textContent)).toEqual(["EVE", "ANN", "BOB", "CAT"]);
    unmount();
    render(<CallView snapshot={many} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Minimize meeting" }));
    expect(document.querySelectorAll(".bc-call-mini-people figcaption")).toHaveLength(4);
    localStorage.removeItem("bc.call.miniMore");
  });

  it("keeps the call in a window on top of everything while its tab is left (T-1032)", async () => {
    const frame = document.createElement("iframe");
    document.body.appendChild(frame);
    const win = frame.contentWindow!;
    const close = vi.fn();
    Object.defineProperty(win, "close", { configurable: true, value: close });
    const requestWindow = vi.fn(() => Promise.resolve(win));
    Object.assign(window, { documentPictureInPicture: { requestWindow } });
    const actions = new Map<string, (() => void) | null>();
    Object.defineProperty(navigator, "mediaSession", { configurable: true, value: { setActionHandler: (name: string, run: (() => void) | null) => actions.set(name, run) } });
    const onHangUp = vi.fn();
    const watermark = { sharedContent: true, video: true, text: "me@acme.test" };
    const { unmount } = render(<CallView snapshot={{ ...snapshot, speaker: "bob", video: new Map([["bob", new MediaStream() as unknown as MediaStreamTrack]]) }} connection={connection}
      callId="call-1" onHangUp={onHangUp} watermark={watermark} />);
    // The browser asks for it when the tab is left; asked twice, there is still one.
    await act(async () => { actions.get("enterpictureinpicture")!(); actions.get("enterpictureinpicture")!(); });
    expect(requestWindow).toHaveBeenCalledTimes(1);
    const small = within(win.document.body);
    expect(win.document.querySelector("figcaption")!.textContent).toBe("Bob");
    expect(win.document.querySelector("[data-watermark]")!.getAttribute("data-watermark")).toBe("me@acme.test");
    fireEvent.click(small.getByRole("button", { name: "Mute" }));
    expect(connection.setMic).toHaveBeenCalledWith(false);
    fireEvent.click(small.getByRole("button", { name: "Leave the call" }));
    expect(onHangUp).toHaveBeenCalled();
    // Back on the tab it goes; it can be asked for by hand too, and ends with the call.
    act(() => { document.dispatchEvent(new Event("visibilitychange")); });
    expect(close).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole("button", { name: "Minimize meeting" }));
    await act(async () => { fireEvent.click(within(screen.getByRole("toolbar", { name: "Meeting" })).getByRole("button", { name: "Keep the call on top" })); });
    expect(requestWindow).toHaveBeenCalledTimes(2);
    unmount();
    expect(close).toHaveBeenCalledTimes(2);
    expect(actions.get("enterpictureinpicture")).toBeNull();
    delete (window as { documentPictureInPicture?: unknown }).documentPictureInPicture;
    Reflect.deleteProperty(navigator, "mediaSession");
    frame.remove();
  });

  it("goes on in a small window of the Windows app while its own window is minimised (T-1034)", () => {
    const frame = document.body.appendChild(document.createElement("iframe"));
    const win = frame.contentWindow!;
    const close = vi.fn();
    Object.defineProperty(win, "close", { configurable: true, value: close });
    const openWindow = vi.spyOn(window, "open").mockReturnValue(win);
    const hear = new Set<(event: { data: unknown }) => void>();
    const say = vi.fn();
    Object.assign(window, { chrome: { webview: { postMessage: say, addEventListener: (_: string, l: (event: { data: unknown }) => void) => hear.add(l),
      removeEventListener: (_: string, l: (event: { data: unknown }) => void) => hear.delete(l) } }, bluechatHost: { drawnWindows: true, topWindow: true } });
    const tell = (on: boolean) => act(() => hear.forEach((l) => l({ data: { type: "windowHidden", on } })));
    const { unmount } = render(<CallView snapshot={{ ...snapshot, speaker: "bob" }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    tell(true); tell(true);
    expect(openWindow).toHaveBeenCalledTimes(1);
    expect(openWindow.mock.calls[0]![1]).toBe("bc-call-top");
    expect(win.document.querySelector("figcaption")!.textContent).toBe("Bob");
    fireEvent.click(within(win.document.body).getByRole("button", { name: "Back to the meeting" }));
    expect(say).toHaveBeenCalledWith(JSON.stringify({ type: "showWindow" }));
    expect(close).toHaveBeenCalledTimes(1);
    // Brought back another way, it closes too; the page going away takes it along.
    tell(true); tell(false);
    expect(close).toHaveBeenCalledTimes(2);
    tell(true);
    act(() => { window.dispatchEvent(new Event("pagehide")); });
    expect(close).toHaveBeenCalledTimes(3);
    unmount();
    openWindow.mockRestore();
    for (const name of ["chrome", "bluechatHost"]) Reflect.deleteProperty(window, name);
    frame.remove();
  });

  it("shrinks to a smaller window with mic, camera, share and leave, and comes back (T-695)", () => {
    const onHangUp = vi.fn();
    const { container } = render(<CallView snapshot={{ ...snapshot, speaker: "bob" }} connection={connection} callId="call-1" onHangUp={onHangUp} />);
    const root = container.querySelector<HTMLElement>(".bc-call")!;
    expect(root.hasAttribute("data-mini")).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Minimize meeting" }));
    expect(root.hasAttribute("data-mini")).toBe(true);
    const bar = screen.getByRole("toolbar", { name: "Meeting" });
    expect(container.querySelector(".bc-call-mini-stage figcaption")!.textContent).toBe("Bob");
    fireEvent.click(within(bar).getByRole("button", { name: "Mute" }));
    expect(connection.setMic).toHaveBeenCalledWith(false);
    fireEvent.click(within(bar).getByRole("button", { name: "Turn camera on" }));
    expect(connection.setCamera).toHaveBeenCalledWith(true);
    fireEvent.click(within(bar).getByRole("button", { name: "Back to the meeting" }));
    expect(root.hasAttribute("data-mini")).toBe(false);
    expect(screen.queryByRole("toolbar", { name: "Meeting" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Minimize meeting" }));
    fireEvent.click(within(screen.getByRole("toolbar", { name: "Meeting" })).getByRole("button", { name: "Leave the call" }));
    expect(onHangUp).toHaveBeenCalled();
  });

  it("shows a town hall's attendee how many watch, not who: the audience is one number (T-189)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }], audience: 37 };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="att" role={2} permissions={16} onHangUp={() => undefined} />);
    expect(screen.getByText("37 watching")).toBeTruthy();
  });

  it("lets someone report a call they did not start, not the one who started it (T-328)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "bob", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "bob", response: 1, joinedAt: "", role: null, displayName: "Bob" }] };
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Report this call" }));
    fireEvent.change(screen.getByRole("combobox", { name: "Reason" }), { target: { value: "phishing" } });
    fireEvent.click(screen.getByRole("button", { name: "Send report" }));
    await waitFor(() => expect(reportCall).toHaveBeenCalledWith("call-1", "phishing", ""));
    unmount();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="bob" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Report this call" })).toBeNull();
  });

  it("lets me edit my display name for the meeting where it is on, and marks edited names (T-664)", async () => {
    const base = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null };
    const people = [{ userId: "me", response: 1, joinedAt: "", role: 2, displayName: "Me" },
      { userId: "ben", response: 1, joinedAt: "", role: 2, displayName: "Ben (Sales)", nameEdited: true }];
    const view = (namesEditable: boolean) => <CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben (Sales)" }] }} connection={connection}
      callId="call-1" call={{ ...base, participants: people, namesEditable }} me="me" role={2} permissions={31} onHangUp={() => undefined} />;
    const { rerender } = render(view(false));
    expect(screen.getAllByText("(edited)").length).toBe(1); // on Ben's tile
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    expect(screen.getAllByText("(edited)").length).toBe(2);
    expect(screen.queryByRole("button", { name: "Edit display name" })).toBeNull();

    rerender(view(true));
    fireEvent.click(screen.getByRole("button", { name: "Edit display name" }));
    const field = screen.getByRole("textbox", { name: "Your name in this meeting" });
    expect((field as HTMLInputElement).value).toBe("Me");
    expect(field.getAttribute("maxlength")).toBe("100");
    fireEvent.change(field, { target: { value: "  Me (Hanoi) " } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(setName).toHaveBeenCalledWith("call-1", "Me (Hanoi)"));
    await waitFor(() => expect(screen.queryByRole("textbox", { name: "Your name in this meeting" })).toBeNull());
  });

  it("leaves a presenter whose organisation limits presenters without muting, removing, mics or hands of others (T-665)", () => {
    const base = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: 1, displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", role: 2, displayName: "Bob" }] };
    const view = (presentersLimited: boolean) => <CallView snapshot={{ ...snapshot, hands: ["bob"] }} connection={connection} callId="call-1"
      call={{ ...base, presentersLimited }} me="me" role={1} permissions={7} onHangUp={() => undefined} />;
    const { rerender } = render(view(false));
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    for (const name of ["Mute everyone", "Lower all hands", "Mute Bob", "Remove Bob from the meeting", "Disable mic for Bob", "Lower Bob's hand"]) {
      expect(screen.getByRole("button", { name })).toBeTruthy();
    }

    rerender(view(true));
    for (const name of ["Mute everyone", "Lower all hands", "Mute Bob", "Remove Bob from the meeting", "Disable mic for Bob", "Lower Bob's hand"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
  });

  it("says when my organisation turns video off both ways (T-671)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Me" }] };
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" role={0} permissions={1 | 16384}
      onHangUp={() => undefined} />);
    expect(screen.getByText(/Your organisation turns video off for you/)).toBeTruthy();
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" role={0} permissions={3} onHangUp={() => undefined} />);
    expect(screen.queryByText(/Your organisation turns video off for you/)).toBeNull();
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" role={0} permissions={2 | 32768} onHangUp={() => undefined} />);
    expect(screen.getByText(/Your organisation turns audio off for you/)).toBeTruthy();
  });

  it("puts trust badges in the people panel (T-329)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Me" },
        { userId: "ben", response: 1, joinedAt: "", role: 2, displayName: "Ben", trust: 2, scamSuspected: true }, { userId: "gus", response: 1, joinedAt: "", role: 2, displayName: "Gus", trust: 1 }] };
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben" }, { id: "gus", name: "Gus" }] }} connection={connection} callId="call-1"
      call={call} me="me" role={0} permissions={31} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    expect(screen.getByText("External")).toBeTruthy();
    expect(screen.getByText("Guest")).toBeTruthy();
    expect(screen.getByText("Scam suspected.")).toBeTruthy();
  });

  it("lets a presenter start a meeting with a green room; attendees see no start button (T-600)", async () => {
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null, greenRoom: true } as never);
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Presenter" }] };
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="pre" role={1} permissions={15}
      meetingId="m1" onHangUp={() => undefined} />);
    expect(await screen.findByText("You're in the green room: attendees wait until you start the meeting.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Start meeting" }));
    await waitFor(() => expect(startTownHall).toHaveBeenCalledWith("m1"));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Start meeting" })).toBeNull());
    unmount();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, participants: [{ ...call.participants[0]!, userId: "att", role: 2 }] }}
      me="att" role={2} permissions={3} meetingId="m1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getMeeting).toHaveBeenCalledTimes(2));
    expect(screen.queryByRole("button", { name: "Start meeting" })).toBeNull();
  });

  it("gives a town hall's audience its polls and lets them rewind, the live sound off meanwhile (BUG-372, T-1020)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-27T00:00:00Z" });
    townHallPolls.mockResolvedValue([{ id: "p1", question: "Which topic next?", options: [], closed: false }]);
    rewindIndex.mockResolvedValue({ available: true, startedAt: "", parts: [{ number: 0, startMs: 0, durationMs: 20_000 }] });
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "att", response: 1, joinedAt: "", role: 2, displayName: "Attendee" }] };
    vi.stubGlobal("MediaStream", class { });
    const { container } = render(<CallView snapshot={{ ...snapshot, audio: [{ id: "voice" } as MediaStreamTrack] }} connection={connection} callId="call-1" call={call} me="att" role={2}
      permissions={16} meetingId="m1" onHangUp={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Polls" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Reactions" })).toBeTruthy();
    expect(container.querySelector("audio")!.muted).toBe(false);
    fireEvent.click(await screen.findByRole("button", { name: "Watch from the beginning" }));
    expect(container.querySelector("audio")!.muted).toBe(true);
    expect(screen.getByRole("region", { name: "Earlier in the town hall" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Reactions" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Watch live" }));
    expect(container.querySelector("audio")!.muted).toBe(false);
    expect(screen.queryByRole("region", { name: "Earlier in the town hall" })).toBeNull();
    vi.unstubAllGlobals();
  });

  it("lets the organiser start a town hall from its green room; the attendees wait until then (BUG-125)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: null });
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="org" role={0} permissions={15}
      meetingId="m1" onHangUp={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Start town hall" }));
    await waitFor(() => expect(startTownHall).toHaveBeenCalledWith("m1"));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Start town hall" })).toBeNull());
    unmount();
    // A presenter waits with the others in the green room: only organisers start it.
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, participants: [{ ...call.participants[0]!, userId: "pre", role: 1 }] }}
      me="pre" role={1} permissions={15} meetingId="m1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getOptions).toHaveBeenCalled());
    expect(screen.queryByRole("button", { name: "Start town hall" })).toBeNull();
  });

  it("zooms and pans a shared screen from the keyboard (T-384, T-385)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const sharing = { ...snapshot, participants: [{ id: "lan", name: "Lan" }], sharing: ["lan"], video: new Map([["screen:lan", {} as MediaStreamTrack]]) };
    render(<CallView snapshot={sharing} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const percent = () => screen.getByRole("group", { name: "Zoom the shared screen" }).textContent;
    const scroll = document.querySelector(".bc-call-screen-scroll") as HTMLDivElement;
    const scrollBy = vi.fn();
    scroll.scrollBy = scrollBy as unknown as typeof scroll.scrollBy;
    fireEvent.keyDown(window, { code: "Equal", altKey: true, shiftKey: true });
    fireEvent.keyDown(window, { code: "NumpadAdd", altKey: true, shiftKey: true });
    expect(percent()).toContain("200%");
    fireEvent.keyDown(window, { code: "Minus", altKey: true, shiftKey: true });
    expect(percent()).toContain("150%");
    fireEvent.keyDown(window, { code: "ArrowRight", altKey: true, shiftKey: true });
    expect(scrollBy).toHaveBeenCalledWith(expect.objectContaining({ top: 0 }));
    expect((scrollBy.mock.lastCall![0] as { left: number }).left).toBeGreaterThanOrEqual(0);
    fireEvent.keyDown(window, { code: "Digit0", altKey: true, shiftKey: true });
    expect(percent()).toContain("100%");
    // Pinch on a touchpad (T-826): a wheel turn with Ctrl zooms the screen, not the page; a plain wheel turn only scrolls.
    const pinchOut = new WheelEvent("wheel", { deltaY: -69.3, ctrlKey: true, cancelable: true });
    act(() => { scroll.dispatchEvent(pinchOut); });
    expect(pinchOut.defaultPrevented).toBe(true);
    expect(percent()).toContain("200%");
    act(() => { scroll.dispatchEvent(new WheelEvent("wheel", { deltaY: -500, cancelable: true })); });
    expect(percent()).toContain("200%");
    act(() => { scroll.dispatchEvent(new WheelEvent("wheel", { deltaY: 1000, ctrlKey: true, cancelable: true })); });
    expect(percent()).toContain("100%");
    vi.unstubAllGlobals();
  });

  it("lets a producer choose which presenters a town hall's audience sees (T-334)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-13T00:00:00Z" });
    getOptions.mockResolvedValue({ productionControl: "Presenters", producerIds: [] });
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const people = { ...snapshot, participants: [{ id: "pre", name: "Pre" }, { id: "lan", name: "Lan" }, { id: "ann", name: "Ann" }], sharing: ["lan"],
      video: new Map([["screen:lan", {} as MediaStreamTrack]]) };
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "pre", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Pre" }, { userId: "lan", response: 1, joinedAt: "", role: 1, displayName: "Lan" },
        { userId: "ann", response: 1, joinedAt: "", role: 2, displayName: "Ann" }] };
    const { rerender } = render(<CallView snapshot={people} connection={connection} callId="call-1" call={call} me="pre" role={1} permissions={15 | 128}
      meetingId="m1" onHangUp={() => undefined} />);
    // Everyone on stage shows until a choice; an attendee has no such button.
    await waitFor(() => expect(getOptions).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole("button", { name: "Take Lan off the attendees' screen" }));
    expect(connection.setOnScreen).toHaveBeenCalledWith(["pre", "screen:lan"]);
    expect(screen.queryByRole("button", { name: "Take Ann off the attendees' screen" })).toBeNull();
    rerender(<CallView snapshot={{ ...people, onScreen: ["pre"] }} connection={connection} callId="call-1" call={call} me="pre" role={1} permissions={15 | 128}
      meetingId="m1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Bring Lan on the attendees' screen" }));
    expect(connection.setOnScreen).toHaveBeenLastCalledWith(["pre", "lan"]);
    // Lan's shared screen is put on too, separately (Teams: shared screens are brought on screen by those who produce).
    fireEvent.click(screen.getByRole("button", { name: "Show Lan's screen to attendees" }));
    expect(connection.setOnScreen).toHaveBeenLastCalledWith(["pre", "screen:lan"]);
    fireEvent.click(screen.getByRole("button", { name: "Show everything to attendees" }));
    expect(connection.setOnScreen).toHaveBeenLastCalledWith(null);
    vi.unstubAllGlobals();
  });

  it("lets the organiser of a meeting that manages what attendees see bring presenters on and off screen (T-601)", async () => {
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null, managesAttendeeView: true } as never);
    const people = { ...snapshot, participants: [{ id: "lan", name: "Lan" }, { id: "ann", name: "Ann" }] };
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Org" }, { userId: "lan", response: 1, joinedAt: "", role: 1, displayName: "Lan" },
        { userId: "ann", response: 1, joinedAt: "", role: 2, displayName: "Ann" }] };
    render(<CallView snapshot={people} connection={connection} callId="call-1" call={call} me="org" role={0} permissions={15 | 16}
      meetingId="m1" onHangUp={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Take Lan off the attendees' screen" }));
    expect(connection.setOnScreen).toHaveBeenCalledWith([]);
    expect(screen.queryByRole("button", { name: "Take Ann off the attendees' screen" })).toBeNull();
    // An attendee is brought on screen from the people list (T-602): the server gives her mic and camera, and she joins what attendees see.
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    fireEvent.click(screen.getByRole("button", { name: "Bring Ann on screen" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "BringOnScreen", ["ann"]);
    expect(screen.queryByRole("button", { name: "Bring Lan on screen" })).toBeNull();
    // An ordinary meeting has no such control.
    cleanup();
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null });
    render(<CallView snapshot={people} connection={connection} callId="call-1" call={call} me="org" role={0} permissions={15 | 16}
      meetingId="m1" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Take Lan off the attendees' screen" })).toBeNull();
  });

  it("lets a producer choose how the audience sees shared content, and the audience sees it that way (T-502)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-13T00:00:00Z" });
    getOptions.mockResolvedValue({ productionControl: "Presenters", producerIds: [] });
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const people = { ...snapshot, participants: [{ id: "pre", name: "Pre" }, { id: "lan", name: "Lan" }], sharing: ["lan"],
      video: new Map([["screen:lan", {} as MediaStreamTrack]]) };
    const producing = render(<CallView snapshot={people} connection={connection} callId="call-1" me="pre" role={1} permissions={15 | 128}
      meetingId="m1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getOptions).toHaveBeenCalled());
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    expect((await screen.findByLabelText("Content focus") as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByLabelText("Content only"));
    expect(connection.setStageLayout).toHaveBeenCalledWith("contentOnly");
    fireEvent.click(screen.getByLabelText("Dynamic: presenters arranged as they are added"));
    expect(connection.setStageLayout).toHaveBeenCalledWith("dynamic");
    producing.rerender(<CallView snapshot={{ ...people, stageLayout: "contentOnly", stageLayoutBy: "Mai" }} connection={connection} callId="call-1" me="pre"
      role={1} permissions={15 | 128} meetingId="m1" onHangUp={() => undefined} />);
    expect(screen.getByText("Last changed by Mai")).toBeTruthy();
    producing.unmount();
    // A view-only attendee: the shared screen alone, their own layout buttons locked.
    const setView = vi.fn();
    const watching = { ...connection, setView } as unknown as CallConnection;
    const { rerender } = render(<CallView snapshot={{ ...people, stageLayout: "contentOnly" }} connection={watching} callId="call-1" permissions={0}
      onHangUp={() => undefined} />);
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["lan"], tiles: [] });
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    expect((screen.getByRole("button", { name: "Grid" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByText("The organisers chose how you see shared content.")).toBeTruthy();
    expect(screen.queryByLabelText("Content only")).toBeNull();
    // Speaker focus: the presenters emphasised, the content smaller.
    rerender(<CallView snapshot={{ ...people, stageLayout: "speakers" }} connection={watching} callId="call-1" permissions={0} onHangUp={() => undefined} />);
    expect(setView.mock.lastCall![0]).toMatchObject({ screens: ["lan"], tiles: ["pre", "lan"] });
    expect((document.querySelector(".bc-call-screen") as HTMLElement).style.blockSize).toBe("40vh");
    // Without shared content their own layout is back.
    rerender(<CallView snapshot={{ ...people, sharing: [], stageLayout: "speakers" }} connection={watching} callId="call-1" permissions={0} onHangUp={() => undefined} />);
    expect((screen.getByRole("button", { name: "Grid" }) as HTMLButtonElement).disabled).toBe(false);
    // The speaker layouts while nothing is shared (T-854): Classic, one presenter with the whole camera picture; Dynamic, all presenters.
    rerender(<CallView snapshot={{ ...people, sharing: [], speakerLayout: "classic" }} connection={watching} callId="call-1" permissions={0} onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-grid")?.getAttribute("data-speakers")).toBe("classic");
    expect(document.querySelector(".bc-call-grid")?.getAttribute("data-layout")).toBe("speaker");
    rerender(<CallView snapshot={{ ...people, sharing: [], speakerLayout: "dynamic" }} connection={watching} callId="call-1" permissions={0} onHangUp={() => undefined} />);
    expect(setView.mock.lastCall![0]).toMatchObject({ tiles: ["pre", "lan"] });
    expect(document.querySelector(".bc-call-grid")?.getAttribute("data-speakers")).toBe("dynamic");
    vi.unstubAllGlobals();
  });

  it("puts my video beside my shared content with my camera on, and shows others' that way (T-503)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const mine = { ...snapshot, sharingScreen: true, cameraOn: false };
    const { rerender } = render(<CallView snapshot={mine} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect((screen.getByRole("button", { name: "Me beside my content" }) as HTMLButtonElement).disabled).toBe(true);
    rerender(<CallView snapshot={{ ...mine, cameraOn: true }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Me beside my content" }));
    expect(connection.setBesideContent).toHaveBeenCalledWith(true);
    // T-717: where and how wide, once beside.
    rerender(<CallView snapshot={{ ...mine, cameraOn: true, besideContent: true }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.change(screen.getByLabelText("Position"), { target: { value: "right" } });
    expect(connection.setBesideLayout).toHaveBeenCalledWith("right", 28);
    fireEvent.change(screen.getByLabelText("Size"), { target: { value: "40" } });
    expect(connection.setBesideLayout).toHaveBeenLastCalledWith("left", 40);
    // Lan shares beside her content: her video inside the screen's frame, not again among the tiles.
    const lan = { ...snapshot, participants: [{ id: "lan", name: "Lan" }, { id: "ann", name: "Ann" }], sharing: ["lan"],
      states: { lan: { mic: true, camera: true, beside: true } }, video: new Map([["screen:lan", {} as MediaStreamTrack], ["lan", {} as MediaStreamTrack]]) };
    rerender(<CallView snapshot={lan} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const frame = document.querySelector(".bc-call-screen") as HTMLElement;
    expect(frame.classList.contains("bc-call-screen-beside")).toBe(true);
    expect(frame.querySelector(".bc-call-beside video")).toBeTruthy();
    expect(frame.style.gridTemplateColumns).toBe("minmax(8rem, 28%) 1fr");
    // She moves her video right and makes it wider: everyone sees it (T-717).
    rerender(<CallView snapshot={{ ...lan, states: { lan: { mic: true, camera: true, beside: true, side: "right", size: 40 } } }} connection={connection}
      callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const moved = document.querySelector(".bc-call-screen") as HTMLElement;
    expect(moved.dataset.side).toBe("right");
    expect(moved.style.gridTemplateColumns).toBe("1fr minmax(8rem, 40%)");
    const tiles = [...document.querySelectorAll(".bc-call-grid > figure figcaption")].map((c) => c.textContent ?? "");
    expect(tiles.some((name) => name.includes("Ann"))).toBe(true);
    expect(tiles.some((name) => name.includes("Lan"))).toBe(false);
    vi.unstubAllGlobals();
  });

  it("shows an attendee whose name the meeting hides as an attendee (T-507)", () => {
    const hidden = { ...snapshot, participants: [{ id: "a", name: "An" }, { id: "b", name: "" }] };
    render(<CallView snapshot={hidden} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const names = [...document.querySelectorAll(".bc-call-grid > figure figcaption")].map((c) => c.textContent ?? "");
    expect(names.some((name) => name.includes("Attendee"))).toBe(true);
    expect(names.some((name) => name.includes("An"))).toBe(true);
  });

  it("queues on-screen changes in preview and sends them live together (T-334)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-13T00:00:00Z" });
    getOptions.mockResolvedValue({ productionControl: "Presenters", attendeeView: "Preview", producerIds: [] });
    const setOnScreen = vi.fn();
    const live = { ...connection, setOnScreen } as unknown as CallConnection;
    const people = { ...snapshot, participants: [{ id: "pre", name: "Pre" }, { id: "lan", name: "Lan" }] };
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "pre", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Pre" }, { userId: "lan", response: 1, joinedAt: "", role: 1, displayName: "Lan" }] };
    render(<CallView snapshot={people} connection={live} callId="call-1" call={call} me="pre" role={1} permissions={15 | 128}
      meetingId="m1" onHangUp={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Take Lan off the attendees' screen" }));
    expect(setOnScreen).not.toHaveBeenCalled();
    expect(screen.getByRole("button", { name: "Bring Lan on the attendees' screen" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Send live" }));
    expect(setOnScreen).toHaveBeenCalledWith(["pre"]);
  });

  it("shows no on-screen controls when the town hall turned them off (T-334)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-13T00:00:00Z" });
    getOptions.mockResolvedValue({ productionControl: "Presenters", attendeeView: "Off", producerIds: [] });
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "pre", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Pre" }, { userId: "lan", response: 1, joinedAt: "", role: 1, displayName: "Lan" }] };
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "pre", name: "Pre" }, { id: "lan", name: "Lan" }] }} connection={connection} callId="call-1"
      call={call} me="pre" role={1} permissions={15 | 128} meetingId="m1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getOptions).toHaveBeenCalled());
    await screen.findByRole("button", { name: "End the meeting for everyone" });
    expect(screen.queryByRole("button", { name: "Take Lan off the attendees' screen" })).toBeNull();
  });

  it("lets those running a live town hall restart it, back to the green room; attendees cannot (T-658)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: "2026-12-15T08:00:00Z" });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="org" role={0} permissions={15}
      meetingId="m1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getMeeting).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole("button", { name: "Restart event" }));
    await waitFor(() => expect(restartTownHall).toHaveBeenCalledWith("m1"));
    expect(await screen.findByRole("button", { name: "Start town hall" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Restart event" })).toBeNull();
    unmount();
    confirm.mockRestore();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, participants: [{ ...call.participants[0]!, userId: "ann", role: 2 }] }}
      me="ann" role={2} permissions={8} meetingId="m1" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Restart event" })).toBeNull();
  });

  it("lets a presenter made producer start and end the town hall (T-334)", async () => {
    getMeeting.mockResolvedValue({ type: 5, eventStartedAt: null });
    getOptions.mockResolvedValue({ productionControl: "Specific", producerIds: ["pre"] });
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "pre", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Presenter" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="pre" role={1} permissions={15}
      meetingId="m1" onHangUp={() => undefined} />);
    expect(await screen.findByRole("button", { name: "Start town hall" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "End the meeting for everyone" })).toBeTruthy();
  });

  it("offers breakout rooms in a meeting but not in a town hall (T-331)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const view = (type: number) => {
      getMeeting.mockResolvedValue({ type, eventStartedAt: "2026-12-13T00:00:00Z" });
      return render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="org" role={0} permissions={15}
        meetingId="m1" onSwitch={() => undefined} onHangUp={() => undefined} />);
    };
    const { unmount } = view(0);
    await waitFor(() => expect(getMeeting).toHaveBeenCalled());
    expect(screen.getByRole("button", { name: "Breakout rooms" })).toBeTruthy();
    unmount();
    getMeeting.mockClear();
    view(5);
    await waitFor(() => expect(getMeeting).toHaveBeenCalled());
    await waitFor(() => expect(screen.queryByRole("button", { name: "Breakout rooms" })).toBeNull());
  });

  it("says why recording did not start instead of doing nothing (BUG-119)", async () => {
    const { ApiError } = await import("../api/errors");
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    setRecording.mockRejectedValueOnce(new ApiError(403, "recording_disabled", "Forbidden"));
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    fireEvent.click(screen.getByRole("button", { name: "Confirm" }));
    expect(await screen.findByText("Your organisation's policy does not allow recording this meeting.")).toBeTruthy();
    setRecording.mockRejectedValueOnce(new ApiError(503, "recorder_unavailable", "Service Unavailable"));
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    fireEvent.click(screen.getByRole("button", { name: "Confirm" }));
    expect(await screen.findByText("Recording could not start. Try again in a moment.")).toBeTruthy();
  });

  it("asks what to record before recording, audio only included (T-885)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Start recording" }));
    const choice = screen.getByRole("dialog", { name: "Choose what to record" });
    expect(setRecording).not.toHaveBeenCalled();
    fireEvent.change(within(choice).getByLabelText("What to record"), { target: { value: "audio" } });
    fireEvent.click(within(choice).getByRole("button", { name: "Confirm" }));
    await waitFor(() => expect(setRecording).toHaveBeenCalledWith("call-1", true, true));
  });

  it("parks a call and shows its code; the others see it parked (T-535)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }] };
    const view = (parked: boolean) => <CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, parked }}
      permissions={15} onHangUp={() => undefined} />;
    const { rerender, unmount } = render(view(false));
    fireEvent.click(screen.getByRole("button", { name: "Park call" }));
    expect(await screen.findByText("Call parked. Code to pick it up: 123456")).toBeTruthy();
    rerender(view(true));
    expect(screen.queryByRole("button", { name: "Park call" })).toBeNull();
    expect(screen.queryByText("This call is parked. Someone will pick it up soon.")).toBeNull(); // the one who parked it sees the code
    unmount();
    render(view(true));
    expect(screen.getByText("This call is parked. Someone will pick it up soon.")).toBeTruthy();
  });

  it("transfers a one-on-one call to someone found by name, then hangs up (T-779)", async () => {
    people.mockResolvedValue([{ userId: "cara", displayName: "Cara" }, { userId: "bob", displayName: "Bob" }]);
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", displayName: "Bob" }] };
    const hangUp = vi.fn();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={hangUp} />);
    fireEvent.click(screen.getByRole("button", { name: "Transfer" }));
    fireEvent.change(screen.getByLabelText("Search people"), { target: { value: "ca" } });
    fireEvent.click(screen.getByLabelText("Ring back if there's no answer"));
    // Call context for Cara (T-784).
    fireEvent.change(screen.getByLabelText("Call topic (optional)"), { target: { value: "Billing question" } });
    fireEvent.change(screen.getByLabelText("Summary for the person you transfer to"), { target: { value: "Invoice 42" } });
    const now = await screen.findByRole("button", { name: "Transfer now" });
    expect(screen.getAllByRole("button", { name: "Transfer now" })).toHaveLength(1); // Bob, already in it, is not offered
    fireEvent.click(now);
    await waitFor(() => expect(hangUp).toHaveBeenCalled());
    expect(transfer).toHaveBeenCalledWith("call-1", "cara", true, false, { topic: "Billing question", summary: "Invoice 42" });
    // Or straight to her voicemail (T-781).
    fireEvent.click(screen.getByRole("button", { name: "Transfer" }));
    fireEvent.change(screen.getByLabelText("Search people"), { target: { value: "ca" } });
    fireEvent.click(await screen.findByRole("button", { name: "Transfer to Cara's voicemail" }));
    await waitFor(() => expect(transfer).toHaveBeenLastCalledWith("call-1", "cara", false, true, undefined));
  });

  it("suggests the people I last transferred to beneath the search, until I type a name (T-836)", async () => {
    transferSuggestions.mockResolvedValue([{ userId: "dan", displayName: "Dan" }, { userId: "bob", displayName: "Bob" }]);
    people.mockResolvedValue([{ userId: "cara", displayName: "Cara" }]);
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", displayName: "Bob" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Transfer" }));
    const list = await screen.findByRole("list", { name: "Suggested" });
    expect(list.textContent).toContain("Dan");
    expect(list.textContent).not.toContain("Bob"); // already in the call
    fireEvent.click(within(list).getByRole("button", { name: "Transfer now" }));
    await waitFor(() => expect(transfer).toHaveBeenLastCalledWith("call-1", "dan", false, false, undefined));
  });

  it("consults someone first: a call puts this one on hold, or their chat opens (T-838)", async () => {
    transferSuggestions.mockResolvedValue([{ userId: "dan", displayName: "Dan" }]);
    people.mockResolvedValue([{ userId: "cara", displayName: "Cara" }]);
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", displayName: "Bob" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Consult" }));
    const dialog = screen.getByRole("dialog", { name: "Consult" });
    expect((within(dialog).getByRole("button", { name: "Start a call" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(await within(dialog).findByRole("button", { name: "Choose" }));
    fireEvent.click(within(dialog).getByRole("button", { name: "Start a call" }));
    await waitFor(() => expect(startCall).toHaveBeenCalledWith("chat-dan", false));
    // Or a chat, found by name.
    fireEvent.click(screen.getByRole("button", { name: "Consult" }));
    fireEvent.change(screen.getByLabelText("Search people"), { target: { value: "ca" } });
    const opened = vi.fn();
    window.addEventListener("bc:open-chat", (event) => opened((event as CustomEvent<string>).detail), { once: true });
    fireEvent.click(await screen.findByRole("button", { name: "Choose" }));
    expect(screen.getByText("Consult Cara")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Open chat" }));
    await waitFor(() => expect(opened).toHaveBeenCalledWith("chat-cara"));
  });

  it("asks for no suggestions when only adding people", () => {
    transferSuggestions.mockClear();
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", displayName: "Bob" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={vi.fn()} />);
    expect(transferSuggestions).not.toHaveBeenCalled();
  });

  it("shows a shield with the security code in an end-to-end encrypted call, without transfer, park, recording or adding people (T-790)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      endToEnd: true, participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "bob", response: 1, joinedAt: "", displayName: "Bob" }] };
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={() => undefined} />);
    const shield = screen.getByRole("button", { name: "End-to-end encrypted" });
    expect(shield.getAttribute("title")).toContain("Waiting for the other person");
    for (const name of ["Transfer", "Park call", "Start recording", "Add people"]) expect(screen.queryByRole("button", { name })).toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, e2eeCode: "1234 5678 9012 3456 7890" }} connection={connection} callId="call-1" call={call} permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "End-to-end encrypted" }));
    expect(document.querySelector(".bc-call-e2ee strong")?.textContent).toBe("1234 5678 9012 3456 7890");
    expect(screen.getByRole("button", { name: "End-to-end encrypted" }).getAttribute("title")).toBe("End-to-end encrypted. Security code: 1234 5678 9012 3456 7890");
  });

  it("in an end-to-end encrypted meeting says so behind the shield, keeps Add people and hides real-time text (T-791)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      endToEnd: true, participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" role={0} permissions={15 | 1024} meetingId="m1" onHangUp={() => undefined} />);
    const shield = screen.getByRole("button", { name: "End-to-end encrypted" });
    expect(shield.getAttribute("title")).toBe("End-to-end encrypted meeting: only the people in it can see and hear it.");
    expect(screen.getByRole("button", { name: "Add people" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Turn on real-time text" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Start recording" })).toBeNull();
  });

  it("shows the context of a call transferred to me behind its Context button (T-784)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "alice", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      contextFor: "me", participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }, { userId: "alice", response: 1, joinedAt: "", displayName: "Alice" }] };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(await screen.findByRole("button", { name: "Context" }));
    const pane = screen.getByRole("complementary", { name: "Context" });
    expect(pane.textContent).toContain("Billing question");
    expect(pane.textContent).toContain("Invoice 42 was charged twice.");
    expect(pane.textContent).toContain("From Bob");
    expect(callContext).toHaveBeenCalledWith("call-1");
  });

  it("lets someone with delegates lock a call against them, and unlock it (T-533)", async () => {
    const { useSession } = await import("../store/session");
    const before = useSession.getState().settings;
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", displayName: "Me" }] };
    const view = (locked: boolean) => <CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, delegatesLocked: locked }}
      permissions={15} onHangUp={() => undefined} />;
    const { rerender } = render(view(false));
    expect(screen.queryByRole("button", { name: "Lock call" })).toBeNull(); // no delegates: nothing to lock
    act(() => useSession.setState({ settings: { ...before!, delegates: ["d1"] } }));
    fireEvent.click(screen.getByRole("button", { name: "Lock call" }));
    expect(setDelegatesLocked).toHaveBeenCalledWith("call-1", true);
    rerender(view(true));
    fireEvent.click(screen.getByRole("button", { name: "Unlock call" }));
    expect(setDelegatesLocked).toHaveBeenCalledWith("call-1", false);
    act(() => useSession.setState({ settings: before }));
  });

  it("offers no recording to someone whose meeting policy does not allow it, but lets a running one be stopped (BUG-134)", async () => {
    const { useSession } = await import("../store/session");
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), cloudRecording: false } as never });
    try {
      const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(screen.queryByRole("button", { name: "Start recording" })).toBeNull();
      rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, recording: { startedBy: "other" } } as never} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(screen.getByRole("button", { name: "Stop recording" })).toBeTruthy();
    } finally {
      useSession.setState({ me: before });
    }
  });

  it("sounds when recording starts and stops if the calling policy says so, not for one already running (T-806)", async () => {
    const { useSession } = await import("../store/session");
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const recording = { ...call, recording: { startedBy: "other" } } as never;
    const before = useSession.getState().me;
    chime.mockClear();
    // The tone is followed by a spoken sentence (T-858).
    const said: string[] = [];
    const speech = { speak: (u: { text: string }) => said.push(u.text), cancel: () => undefined };
    vi.stubGlobal("speechSynthesis", speech);
    vi.stubGlobal("SpeechSynthesisUtterance", class { lang = ""; constructor(public text: string) {} });
    try {
      useSession.setState({ me: { ...(before ?? {}), recordingAudioNotification: false } as never });
      const { rerender, unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
      rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={recording} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(chime).not.toHaveBeenCalled();
      unmount();
      act(() => useSession.setState({ me: { ...(before ?? {}), recordingAudioNotification: true } as never }));
      const again = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={recording} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(chime).not.toHaveBeenCalled();
      again.rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(chime).toHaveBeenLastCalledWith("low");
      again.rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={recording} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(chime).toHaveBeenLastCalledWith("bright");
      expect(chime).toHaveBeenCalledTimes(2);
      expect(said).toEqual(["Recording has stopped.", "This call is now being recorded."]);
    } finally {
      vi.unstubAllGlobals();
      useSession.setState({ me: before });
    }
  });

  it("records a one-on-one call as the calling policy says, not the meeting policy (T-637)", async () => {
    const { useSession } = await import("../store/session");
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null, oneOnOne: true,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), cloudRecording: false, callRecording: true } as never });
    try {
      const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(screen.getByRole("button", { name: "Start recording" })).toBeTruthy();
      act(() => useSession.setState({ me: { ...(before ?? {}), cloudRecording: true, callRecording: false } as never }));
      rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call }} role={0} permissions={15} onHangUp={() => undefined} />);
      expect(screen.queryByRole("button", { name: "Start recording" })).toBeNull();
    } finally {
      useSession.setState({ me: before });
    }
  });

  it("tells a guest the call is being recorded: the node says so, there is no call record to read (BUG-118)", () => {
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.queryByText("This meeting is being recorded")).toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, recording: true }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByText("This meeting is being recorded")).toBeTruthy();
  });

  it("holds and says when the others hold", () => {
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Hold" }));
    expect(connection.setHold).toHaveBeenCalledWith(true);
    rerender(<CallView snapshot={{ ...snapshot, held: ["bob"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("status").textContent).toBe("The call is on hold");
    rerender(<CallView snapshot={{ ...snapshot, onHold: true }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("button", { name: "Resume" })).toBeTruthy();
  });

  it("in a meeting offers no Hold, and shows who is away on another call instead of music (T-926)", () => {
    holdTone.mockClear();
    render(<CallView snapshot={{ ...snapshot, held: ["bob"] }} connection={connection} callId="call-1" meetingId="m1" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Hold" })).toBeNull();
    expect(screen.getByText("On hold")).toBeTruthy();
    expect(screen.queryByText("The call is on hold")).toBeNull();
    expect(holdTone).not.toHaveBeenCalled();
  });

  it("turns real-time text on for everyone after asking, and shows it once the node says it is on (T-639)", () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={1 | 1024} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Turn on real-time text" }));
    expect(confirm).toHaveBeenCalled();
    expect(connection.turnOnRtt).toHaveBeenCalled();
    rerender(<CallView snapshot={{ ...snapshot, rtt: true, rttFeed: [{ participant: "bob", text: "Hello" }] }} connection={connection} callId="call-1"
      permissions={1 | 1024} onHangUp={() => undefined} />);
    expect(screen.getByRole("complementary", { name: "Real-time text" })).toBeTruthy();
    expect(screen.getByText("Hello")).toBeTruthy();
    confirm.mockRestore();
    cleanup();
    // Without the right (policy, webinar, town hall) nobody can turn it on from here.
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={1} onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Turn on real-time text" })).toBeNull();
  });

  it("opens a town hall's attendee chat where the organiser turned it on, and shows it to read once comments came (T-647)", () => {
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={16} onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Attendee chat" })).toBeNull();
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={16 | 4096} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Attendee chat" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Write a message" }), { target: { value: "Great talk" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(connection.comment).toHaveBeenCalledWith("Great talk");
    // Comments from before the organiser turned it off stay to read; a hidden attendee reads as "Attendee".
    rerender(<CallView snapshot={{ ...snapshot, comments: [{ id: 1, participant: "x", name: "", text: "Hi all", at: 0 }] }} connection={connection}
      callId="call-1" permissions={16} onHangUp={() => undefined} />);
    expect(screen.getByRole("complementary", { name: "Attendee chat" }).textContent).toContain("Attendee Hi all");
    expect(screen.queryByRole("textbox", { name: "Write a message" })).toBeNull();
  });

  it("plays music on hold unless the calling policy of the one holding turns it off (T-638)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "bob", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "b-o-b", response: 1, joinedAt: "", role: 0, displayName: "Bob" }] };
    const held = { ...snapshot, participants: [{ id: "bob", name: "Bob" }], held: ["bob"] };
    render(<CallView snapshot={held} connection={connection} callId="call-1" call={call} onHangUp={() => undefined} />);
    expect(holdTone).toHaveBeenCalledTimes(1);
    cleanup();
    holdTone.mockClear();
    render(<CallView snapshot={held} connection={connection} callId="call-1" call={{ ...call, silentHold: ["b-o-b"] }} onHangUp={() => undefined} />);
    expect(screen.getByText("The call is on hold")).toBeTruthy();
    expect(holdTone).not.toHaveBeenCalled();
  });

  it("shows everyone of a group call, plays the loudest voices and holds only when all the others hold (T-131)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const group: CallSnapshot = { ...snapshot,
      participants: ["Bob", "Carol", "Dan", "Eve"].map((name) => ({ id: name.toLowerCase(), name })),
      audio: ["a1", "a2", "a3"].map((id) => ({ id, kind: "audio" }) as unknown as MediaStreamTrack),
      states: { dan: { mic: false, camera: false } } as CallSnapshot["states"] };
    const { container, rerender } = render(<CallView snapshot={group} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect([...container.querySelectorAll("figure figcaption")].map((caption) => caption.textContent)).toEqual(["Bob", "Carol", "Dan", "Eve"]);
    expect(container.querySelectorAll("audio")).toHaveLength(3);
    expect(screen.getByLabelText("Dan's microphone is off")).toBeTruthy();
    rerender(<CallView snapshot={{ ...group, held: ["bob", "carol"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.queryByText("The call is on hold")).toBeNull();
    rerender(<CallView snapshot={{ ...group, held: ["bob", "carol", "dan", "eve"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByText("The call is on hold")).toBeTruthy();
    rerender(<CallView snapshot={{ ...group, onHold: true }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(container.querySelectorAll("audio")).toHaveLength(0);
    vi.unstubAllGlobals();
  });

  it("tells me I am in a full meeting view-only (T-719)", () => {
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" conversationId="conv-1" viewOnly onHangUp={() => undefined} />);
    expect(screen.getByText(/joining in view-only mode/)).toBeTruthy();
    // "View-only attendees can't: ... See or participate in the meeting chat."
    expect(screen.queryByRole("button", { name: "Chat" })).toBeNull();
  });

  it("leaves on all my devices (T-718)", () => {
    const hangUp = vi.fn();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" onHangUp={hangUp} />);
    fireEvent.click(screen.getByRole("button", { name: "Leave on all my devices" }));
    expect(connection.leaveEverywhere).toHaveBeenCalled();
    expect(hangUp).toHaveBeenCalled();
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

  it("invites someone from the search box in the people pane (T-134)", async () => {
    people.mockResolvedValue([{ userId: "ben", displayName: "Ben", email: null }, { userId: "carol", displayName: "Carol", email: null }]);
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: null, displayName: "Me" }, { userId: "ben", response: 1, joinedAt: "", role: null, displayName: "Ben" }] };
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben" }] }} connection={connection} callId="call-1" call={call} me="me"
      role={2} permissions={31} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    const pane = screen.getByRole("complementary", { name: "People" });
    fireEvent.change(within(pane).getByRole("textbox", { name: "Search people" }), { target: { value: "ca" } });
    fireEvent.click(await within(pane).findByRole("button", { name: "Add" })); // Ben is in already: only Carol
    await waitFor(() => expect(invite).toHaveBeenCalledWith("call-1", "carol"));
  });

  it("tells presenters the meeting is full and leaves view-only attendees out of People (T-722)", () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null, atCapacity: true,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: null, displayName: "Me" }, { userId: "ben", response: 1, joinedAt: "", role: null, displayName: "Ben" },
        { userId: "vera", response: 1, joinedAt: "", role: null, displayName: "Vera", viewOnly: true }] };
    const { unmount } = render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben" }, { id: "vera", name: "Vera" }] }} connection={connection}
      callId="call-1" call={call} me="me" role={1} permissions={31} onHangUp={() => undefined} />);
    expect(screen.getByText(/anyone who joins now joins view-only/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    const pane = screen.getByRole("complementary", { name: "People" });
    expect(within(pane).queryByText("Ben")).toBeTruthy();
    expect(within(pane).queryByText("Vera")).toBeNull();
    unmount();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} me="me" role={2} permissions={1} onHangUp={() => undefined} />);
    expect(screen.queryByText(/anyone who joins now joins view-only/)).toBeNull(); // attendees are not told
  });

  it("lists others invited who are not in and rings one to ask them in (T-725)", async () => {
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null, invitees: [{ userId: "ben", email: null, displayName: "Ben", required: true, response: 0 },
      { userId: "cara", email: null, displayName: "Cara", required: false, response: 0 }, { userId: null, email: "x@y.z", displayName: null, required: false, response: 0 }] });
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: 0, displayName: "Me" }, { userId: "ben", response: 1, joinedAt: "", role: 2, displayName: "Ben" }] };
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben" }] }} connection={connection} callId="call-1" call={call} me="me"
      meetingId="m-1" role={0} permissions={31} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    const pane = screen.getByRole("complementary", { name: "People" });
    await waitFor(() => expect(getMeeting).toHaveBeenCalledWith("m-1"));
    expect(await within(pane).findByText("Others invited (1)")).toBeTruthy();
    fireEvent.click(within(pane).getByRole("button", { name: "Ask to join" }));
    await waitFor(() => expect(invite).toHaveBeenCalledWith("call-1", "cara"));
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null });
  });

  it("lets a presenter make an attendee a presenter (T-724)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: false, state: 1, startedBy: "me", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "me", response: 1, joinedAt: "", role: 1, displayName: "Me" }, { userId: "ben", response: 1, joinedAt: "", role: 2, displayName: "Ben" }] };
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ben", name: "Ben" }] }} connection={connection} callId="call-1" call={call} me="me"
      role={1} permissions={31} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    fireEvent.click(within(screen.getByRole("complementary", { name: "People" })).getByRole("button", { name: "Make presenter" }));
    await waitFor(() => expect(setRole).toHaveBeenCalledWith("call-1", "ben", 1));
  });

  it("plays nothing after joining without audio until the mic is on (T-700)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const track = { id: "a1", kind: "audio" } as unknown as MediaStreamTrack;
    const muted = { ...snapshot, micOn: false, audio: [track] };
    const { container, rerender } = render(<CallView snapshot={muted} connection={connection} callId="call-1" noAudio onHangUp={() => undefined} />);
    expect(container.querySelector("audio")!.muted).toBe(true);
    rerender(<CallView snapshot={{ ...muted, micOn: true }} connection={connection} callId="call-1" noAudio onHangUp={() => undefined} />);
    expect(container.querySelector("audio")!.muted).toBe(false);
    vi.unstubAllGlobals();
  });

  it("has no raise hand for an attendee where the meeting does not allow it (T-704)", () => {
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={1 | 2 | 65536} onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Raise your hand" })).toBeNull();
    unmount();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={1 | 2} onHangUp={() => undefined} />);
    expect(screen.getByRole("button", { name: "Raise your hand" })).toBeTruthy();
  });

  it("lets the organiser download the attendance list from People during the meeting (T-703)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    vi.stubGlobal("URL", Object.assign(URL, { createObjectURL: vi.fn(() => "blob:x"), revokeObjectURL: vi.fn() }));
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} meetingId="m1" permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    fireEvent.click(screen.getByRole("button", { name: "Download attendance list" }));
    await waitFor(() => expect(attendanceCsv).toHaveBeenCalledWith("call-1"));
    unmount();
    // An attendee has no such button.
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={2} meetingId="m1" permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    expect(screen.queryByRole("button", { name: "Download attendance list" })).toBeNull();
    vi.unstubAllGlobals();
  });

  it("opens Call health from the controls (T-699)", async () => {
    const stats = vi.fn(() => Promise.resolve(new Map() as unknown as RTCStatsReport));
    render(<CallView snapshot={snapshot} connection={{ ...connection, stats } as unknown as CallConnection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Call health" }));
    expect(await screen.findByRole("complementary", { name: "Call health" })).toBeTruthy();
    await waitFor(() => expect(stats).toHaveBeenCalled());
  });

  it("offers View lobby and Mute these notifications on the lobby notice (T-698)", () => {
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol" },
      ],
    };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
    const notice = screen.getByRole("complementary", { name: "Waiting to join (1)" });
    fireEvent.click(within(notice).getByRole("button", { name: "View lobby" }));
    // People opens, the waiting listed in it without the notice's own buttons.
    const people = screen.getByRole("complementary", { name: "People" });
    expect(within(people).getByRole("button", { name: "Let Carol in" })).toBeTruthy();
    expect(within(people).queryByRole("button", { name: "View lobby" })).toBeNull();
  });

  it("keeps the lobby notice away for the rest of the call once muted", () => {
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol" },
      ],
    };
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Mute these notifications" }));
    expect(screen.queryByRole("complementary", { name: "Waiting to join (1)" })).toBeNull();
    const more = { ...call, participants: [...call.participants, { userId: "eve", response: 4, joinedAt: null, role: 2, displayName: "Eve" }] };
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={more} role={0} permissions={15} onHangUp={() => undefined} />);
    expect(screen.queryByRole("complementary", { name: "Waiting to join (2)" })).toBeNull();
  });

  it("offers no lobby chat when the organiser's meeting policy turns it off (T-802)", () => {
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol" },
      ],
    };
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} lobbyChat={false} onHangUp={() => undefined} />);
    expect(screen.getByRole("complementary", { name: "Waiting to join (1)" })).toBeTruthy();
    expect(screen.queryByRole("textbox", { name: "Message the lobby" })).toBeNull();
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
    expect(screen.getByRole("textbox", { name: "Message the lobby" })).toBeTruthy(); // the organiser writes to the lobby (T-711)
    expect(screen.getByRole("complementary", { name: "Waiting to join (2)" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Let Carol in" }));
    expect(lobby).toHaveBeenCalledWith("call-1", ["carol"], true);
    fireEvent.click(screen.getByRole("button", { name: "Turn Eve away" }));
    expect(lobby).toHaveBeenCalledWith("call-1", ["eve"], false);
    fireEvent.click(screen.getByRole("button", { name: "Let everyone in" }));
    expect(lobby).toHaveBeenCalledWith("call-1", [], true);
    expect(screen.getByText("You're the organiser")).toBeTruthy();
    // Ctrl+Shift+Y does the same from the keyboard (T-386); an attendee's does nothing.
    lobby.mockClear();
    fireEvent.keyDown(window, { code: "KeyY", ctrlKey: true, shiftKey: true });
    expect(lobby).toHaveBeenCalledWith("call-1", [], true);
    lobby.mockClear();

    // An attendee without a microphone: no lobby list, the mic button is locked, no screen sharing.
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={2} permissions={2} onHangUp={() => undefined} />);
    expect(screen.queryByRole("complementary")).toBeNull();
    expect((screen.getByRole("button", { name: "Your microphone is turned off for this meeting" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.queryByRole("button", { name: "Share screen" })).toBeNull();
    expect(screen.getByText("You're an attendee")).toBeTruthy();
    fireEvent.keyDown(window, { code: "KeyY", ctrlKey: true, shiftKey: true });
    expect(lobby).not.toHaveBeenCalled();
  });

  it("lets those who run the meeting change its options during it, and reads them again after (T-374)", async () => {
    getMeeting.mockResolvedValue({ id: "m-1", title: "Weekly", organizerId: "org", invitees: [], type: 0, eventStartedAt: null } as unknown as Awaited<ReturnType<typeof getMeeting>>);
    getOptions.mockResolvedValue({ lobbyBypass: "Organization", presenters: "Everyone", presenterIds: [], attendeeMic: true, attendeeCamera: true, chat: "On",
      reactions: true, recordAutomatically: false, locked: false, hideAttendeeNames: false, allowForwarding: true, coOrganizerIds: [], producerIds: [] } as Awaited<ReturnType<typeof getOptions>>);
    const view = (role: number) => <QueryClientProvider client={new QueryClient()}>
      <CallView snapshot={snapshot} connection={connection} callId="call-1" role={role} permissions={15} meetingId="m-1" me="org" onHangUp={() => undefined} />
    </QueryClientProvider>;
    const { rerender } = render(view(0));
    await waitFor(() => expect(getOptions).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole("button", { name: "Meeting options" }));
    fireEvent.click(await screen.findByLabelText("Lock the meeting (no one else can join)"));
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(setOptions).toHaveBeenCalledWith("m-1", expect.objectContaining({ locked: true })));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Meeting options" })).toBeNull());
    await waitFor(() => expect(getOptions.mock.calls.length).toBeGreaterThanOrEqual(3)); // the room's options and the dialog's, read again
    // An attendee or a presenter has no such button.
    rerender(view(1));
    expect(screen.queryByRole("button", { name: "Meeting options" })).toBeNull();
    getOptions.mockResolvedValue({ producerIds: [] });
    getMeeting.mockResolvedValue({ type: 0, eventStartedAt: null });
  });

  it("offers recording as the meeting's options say, and lets the organiser stop one running (T-371)", async () => {
    const call = { id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [{ userId: "org", response: 1, joinedAt: "", role: 0, displayName: "Organiser" }] };
    getOptions.mockResolvedValue({ producerIds: [], recorders: "NoOne" } as Awaited<ReturnType<typeof getOptions>>);
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={0} permissions={15} meetingId="m-1" onHangUp={() => undefined} />);
    await waitFor(() => expect(screen.queryByRole("button", { name: "Start recording" })).toBeNull());
    rerender(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={{ ...call, recording: true }} role={0} permissions={15} meetingId="m-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("button", { name: "Stop recording" })).toBeTruthy();
    cleanup();

    // Only those who run the meeting: a presenter has no button.
    getOptions.mockResolvedValue({ producerIds: [], recorders: "Organizers" } as Awaited<ReturnType<typeof getOptions>>);
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={1} permissions={15} meetingId="m-1" onHangUp={() => undefined} />);
    await waitFor(() => expect(getOptions).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Start recording" })).toBeNull());
    getOptions.mockResolvedValue({ producerIds: [] });
  });

  it("shows a presenter the lobby only when the meeting lets presenters admit (T-368)", async () => {
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: "org", startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: "pre", response: 1, joinedAt: "", role: 1, displayName: "Presenter" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol" },
      ],
    };
    getOptions.mockResolvedValue({ producerIds: [], lobbyAdmitters: "Organizers" } as Awaited<ReturnType<typeof getOptions>>);
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={1} permissions={15} meetingId="m-1" me="pre" onHangUp={() => undefined} />);
    await waitFor(() => expect(getOptions).toHaveBeenCalledWith("m-1"));
    await waitFor(() => expect(screen.queryByRole("complementary", { name: "Waiting to join (1)" })).toBeNull());
    cleanup();

    getOptions.mockResolvedValue({ producerIds: [], lobbyAdmitters: "OrganizersAndPresenters" } as Awaited<ReturnType<typeof getOptions>>);
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" call={call} role={1} permissions={15} meetingId="m-1" me="pre" onHangUp={() => undefined} />);
    expect(await screen.findByRole("complementary", { name: "Waiting to join (1)" })).toBeTruthy();
    getOptions.mockResolvedValue({ producerIds: [] });
  });

  it("keeps suspected bots and impersonators apart in the lobby and lets the organiser say one in the meeting is not a bot (T-515, T-517)", () => {
    const org = "00000000-0000-0000-0000-0000000000aa";
    const taker = "00000000-0000-0000-0000-0000000000cc";
    const lobbyCall = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: org, startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: org, response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: "carol", response: 4, joinedAt: null, role: 2, displayName: "Carol", guest: true },
        { userId: "dan", response: 4, joinedAt: null, role: 2, displayName: "Dan", guest: true },
        { userId: taker, response: 4, joinedAt: null, role: 2, displayName: "Note taker", guest: true, suspectedBot: true },
        { userId: "mallory", response: 4, joinedAt: null, role: 2, displayName: "IT Helpdesk", trust: 2, scamSuspected: true },
      ],
    };
    const inRoom = { ...snapshot, participants: [{ id: taker.replace(/-/g, ""), name: "Note taker" }] };
    const { rerender } = render(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={lobbyCall} role={0} permissions={15} me={org}
      onHangUp={() => undefined} />);
    const bots = screen.getByRole("region", { name: "Suspected threats (2)" });
    expect(bots.textContent).toContain("Note taker");
    expect(bots.textContent).toContain("leaves them waiting");
    expect(bots.textContent).toContain("IT Helpdesk");
    expect(bots.textContent).toContain("Scam suspected.");
    fireEvent.click(screen.getByRole("button", { name: "Let Note taker in" }));
    expect(lobby).toHaveBeenCalledWith("call-1", [taker], true);
    fireEvent.click(screen.getByRole("button", { name: "Let everyone in" }));
    expect(lobby).toHaveBeenLastCalledWith("call-1", [], true);

    const joined = { ...lobbyCall, participants: [lobbyCall.participants[0]!, { ...lobbyCall.participants[3]!, response: 1, joinedAt: "" }] };
    rerender(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={joined} role={0} permissions={15} me={org} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    expect(screen.getByRole("complementary", { name: "People" }).textContent).toContain("Suspected bot");
    fireEvent.click(screen.getByRole("button", { name: "Note taker is not a bot" }));
    expect(notBot).toHaveBeenCalledWith("call-1", taker);
    // A presenter sees the mark but cannot clear it.
    rerender(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={joined} role={1} permissions={15} me="someone" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Note taker is not a bot" })).toBeNull();
  });

  it("lets the organiser make someone an interpreter and an attendee again, only with interpretation on (T-599)", () => {
    const org = "00000000-0000-0000-0000-0000000000aa";
    const bob = "00000000-0000-0000-0000-0000000000bb";
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: org, startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: org, response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: bob, response: 1, joinedAt: "", role: 2, displayName: "Bob" },
      ],
    };
    const inRoom = { ...snapshot, participants: [{ id: bob.replace(/-/g, ""), name: "Bob" }] };
    const { rerender } = render(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={call} role={0} permissions={15} me={org}
      onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    expect(screen.queryByRole("button", { name: "Make Bob an interpreter" })).toBeNull();
    rerender(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={{ ...call, interpreters: [] }} role={0} permissions={15} me={org}
      onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Make Bob an interpreter" }));
    const pick = screen.getByRole("group", { name: "Make Bob an interpreter" });
    fireEvent.change(within(pick).getByLabelText("Language spoken"), { target: { value: "fr" } });
    fireEvent.click(within(pick).getByRole("button", { name: "Confirm" }));
    expect(makeInterpreter).toHaveBeenCalledWith("call-1", bob, "fr", "vi");
    rerender(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={{ ...call, interpreters: [{ userId: bob, from: "fr", to: "vi" }] }}
      role={0} permissions={15} me={org} onHangUp={() => undefined} />);
    expect(screen.getByRole("complementary", { name: "People" }).textContent).toContain("Interpreter");
    fireEvent.click(screen.getByRole("button", { name: "Make Bob an attendee again" }));
    expect(makeAttendee).toHaveBeenCalledWith("call-1", bob);
  });

  it("lets the organiser mute, promote, remove and end, and follows rights the node changes during the meeting", () => {
    const org = "00000000-0000-0000-0000-0000000000aa";
    const bob = "00000000-0000-0000-0000-0000000000bb";
    const call = {
      id: "call-1", conversationId: "chat-1", video: true, state: 1, startedBy: org, startedAt: "", answeredAt: "", endedAt: null,
      participants: [
        { userId: org, response: 1, joinedAt: "", role: 0, displayName: "Organiser" },
        { userId: bob, response: 1, joinedAt: "", role: 2, displayName: "Bob" },
      ],
    };
    const inRoom = { ...snapshot, participants: [{ id: bob.replace(/-/g, ""), name: "Bob" }] };
    vi.stubGlobal("confirm", () => true);
    const { rerender } = render(<CallView snapshot={inRoom} connection={connection} callId="call-1" call={call} role={0} permissions={15} me={org}
      onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "People" }));
    const people = screen.getByRole("complementary", { name: "People" });
    expect(people.textContent).toContain("Organiser");
    fireEvent.click(screen.getByRole("button", { name: "Mute everyone" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "Mute", undefined);
    fireEvent.click(screen.getByRole("button", { name: "Mute Bob" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "Mute", [bob]);
    fireEvent.click(screen.getByRole("button", { name: "Disable mic for Bob" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "DisableMic", [bob]);
    fireEvent.click(screen.getByRole("button", { name: "Disable camera for Bob" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "DisableCamera", [bob]);
    fireEvent.click(screen.getByRole("button", { name: "Make presenter" }));
    expect(setRole).toHaveBeenCalledWith("call-1", bob, 1);
    fireEvent.click(screen.getByRole("button", { name: "Remove Bob from the meeting" }));
    expect(moderate).toHaveBeenCalledWith("call-1", "Remove", [bob]);
    expect(screen.queryByRole("button", { name: "Mute Organiser" })).toBeNull();
    // No hand up, no "Lower all hands"; with one up, the organiser lowers them all at once (T-377).
    expect(screen.queryByRole("button", { name: "Lower all hands" })).toBeNull();
    rerender(<CallView snapshot={{ ...inRoom, hands: [bob.replace(/-/g, "")] }} connection={connection} callId="call-1" call={call} role={0}
      permissions={15} me={org} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Lower all hands" }));
    expect(connection.lowerHands).toHaveBeenCalledTimes(1);
    // The spotlight from the people list, my own video included, and all of them ended at once (T-1024).
    expect(screen.queryByRole("button", { name: /Stop all spotlights/ })).toBeNull();
    const orgNode = org.replace(/-/g, "");
    const bobNode = bob.replace(/-/g, "");
    fireEvent.click(screen.getByRole("button", { name: "Spotlight Organiser for everyone" }));
    expect(connection.setSpotlight).toHaveBeenLastCalledWith(orgNode, true);
    rerender(<CallView snapshot={{ ...inRoom, spotlights: [orgNode, bobNode] }} connection={connection} callId="call-1" call={call} role={0}
      permissions={15} me={org} onHangUp={() => undefined} />);
    fireEvent.click(within(screen.getByRole("complementary", { name: "People" })).getByRole("button", { name: "End the spotlight on Bob" }));
    expect(connection.setSpotlight).toHaveBeenLastCalledWith(bobNode, false);
    fireEvent.click(screen.getByRole("button", { name: "Stop all spotlights (2)" }));
    expect(connection.stopSpotlights).toHaveBeenCalledTimes(1);
    rerender(<CallView snapshot={{ ...inRoom, spotlights: ["1", "2", "3", "4", "5", "6", "7"] }} connection={connection} callId="call-1" call={call} role={0}
      permissions={15} me={org} onHangUp={() => undefined} />);
    expect((screen.getByRole("button", { name: "Spotlight Organiser for everyone" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "End the meeting for everyone" }));
    expect(end).toHaveBeenCalledWith("call-1");

    // Bob's view after the organiser muted him and took his microphone away: the node's word wins over his ticket.
    rerender(<CallView snapshot={{ ...inRoom, mutedByOthers: true, micOn: false, permissions: 2, hands: [bob.replace(/-/g, "")] }} connection={connection} callId="call-1" call={call}
      role={1} permissions={7} me={bob} onHangUp={() => undefined} />);
    expect(screen.getByText("Someone in the meeting muted you. Unmute to speak.")).toBeTruthy();
    expect((screen.getByRole("button", { name: "Your microphone is turned off for this meeting" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByText("You're an attendee")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "End the meeting for everyone" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Mute everyone" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Lower all hands" })).toBeNull();
    vi.unstubAllGlobals();
  });

  it("turns the microphone back on when its shortcut is pressed again at once (BUG-351)", () => {
    // Pressed as soon as the new state is on screen, before the page has settled.
    const Press = ({ micOn }: { micOn: boolean }) => {
      useLayoutEffect(() => { if (!micOn) window.dispatchEvent(new KeyboardEvent("keydown", { code: "KeyM", ctrlKey: true, shiftKey: true })); }, [micOn]);
      return null;
    };
    const view = (micOn: boolean) => <><CallView snapshot={{ ...snapshot, micOn }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />
      <Press micOn={micOn} /></>;
    const { rerender } = render(view(true));
    rerender(view(false));
    expect(connection.setMic).toHaveBeenLastCalledWith(true);
  });

  it("raises the hand in order, flies reactions and answers the meeting shortcuts", () => {
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={23} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Raise your hand" }));
    expect(connection.setHand).toHaveBeenCalledWith(true);
    fireEvent.click(screen.getByRole("button", { name: "Reactions" }));
    fireEvent.click(screen.getByRole("button", { name: "Applause" }));
    expect(connection.react).toHaveBeenCalledWith("applause");

    // Ctrl+Shift+M / O / K (T-153, T-154).
    fireEvent.keyDown(window, { code: "KeyM", ctrlKey: true, shiftKey: true });
    expect(connection.setMic).toHaveBeenCalledWith(false);
    fireEvent.keyDown(window, { code: "KeyO", ctrlKey: true, shiftKey: true });
    expect(connection.setCamera).toHaveBeenCalledWith(true);
    fireEvent.keyDown(window, { code: "KeyK", ctrlKey: true, shiftKey: true });
    expect(connection.setHand).toHaveBeenLastCalledWith(true);

    // Bob raised his hand after me: his tile says second; my button lowers mine; a reaction from Bob is on screen.
    rerender(<CallView snapshot={{ ...snapshot, hands: ["me", "bob"], reactions: [{ key: 1, participant: "bob", reaction: "love" }],
      states: { bob: { mic: false, camera: false } } }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.getByLabelText("Hand raised, number 2")).toBeTruthy();
    expect(screen.getByLabelText("Bob's microphone is off")).toBeTruthy();
    // The reaction shows on Bob's own tile too (T-379), the newest one when he sent several.
    expect(screen.getByTestId("tile-reaction-bob").textContent).toBe("❤️");
    rerender(<CallView snapshot={{ ...snapshot, hands: ["me", "bob"], reactions: [{ key: 1, participant: "bob", reaction: "love" }, { key: 2, participant: "bob", reaction: "laugh" }],
      states: { bob: { mic: false, camera: false } } }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.getByTestId("tile-reaction-bob").textContent).toBe("😆");
    expect(screen.getByText("Love")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Lower hand" }));
    expect(connection.setHand).toHaveBeenLastCalledWith(false);
    expect(screen.queryByRole("button", { name: "Reactions" })).toBeNull();
  });

  it("says so after a while on a weak network and turns the camera off from the notice (T-342)", () => {
    vi.useFakeTimers();
    const poor = { ...snapshot, quality: "poor" as const, cameraOn: true };
    const { rerender } = render(<CallView snapshot={poor} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.queryByText(/network connection is weak/)).toBeNull();
    act(() => { vi.advanceTimersByTime(6000); });
    expect(screen.getByText(/Turning your camera off may help/)).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: "Turn camera off" }).at(-1)!);
    expect(connection.setCamera).toHaveBeenCalledWith(false);
    expect(screen.queryByText(/network connection is weak/)).toBeNull();
    // Dismissed, it stays away while the network is still weak; a good spell brings it back next time.
    rerender(<CallView snapshot={{ ...poor, quality: "fair" }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    rerender(<CallView snapshot={poor} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    act(() => { vi.advanceTimersByTime(6000); });
    expect(screen.queryByText(/network connection is weak/)).toBeNull();
    rerender(<CallView snapshot={{ ...poor, quality: "good" }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    rerender(<CallView snapshot={{ ...poor, cameraOn: false }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    act(() => { vi.advanceTimersByTime(6000); });
    expect(screen.getByText("Your network connection is weak: others may not see or hear you well.")).toBeTruthy();
    vi.useRealTimers();
  });

  it("offers the organisation's branded reactions beside BlueChat's and flies them with their image (T-341)", () => {
    const rocket = { key: "0123456789abcdef0123456789abcdef", name: "rocket", image: "blob:rocket" };
    const { rerender } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={23} branded={[rocket]} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Reactions" }));
    fireEvent.click(screen.getByRole("button", { name: "Reaction: rocket" }));
    expect(connection.react).toHaveBeenCalledWith(rocket.key);
    rerender(<CallView snapshot={{ ...snapshot, reactions: [{ key: 1, participant: "bob", reaction: rocket.key }, { key: 2, participant: "bob", reaction: "f".repeat(32) }] }}
      connection={connection} callId="call-1" permissions={23} branded={[rocket]} onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-reaction .bc-call-reaction-image")?.getAttribute("src")).toBe("blob:rocket");
    expect(screen.getByText("Reaction: rocket")).toBeTruthy();
    // One this person cannot load (another organisation's, a deleted one) still shows who reacted.
    expect(document.querySelectorAll(".bc-call-reactions .bc-call-reaction")[1]?.textContent).toContain("⭐");
    // Bob's tile shows his newest one (T-379).
    expect(screen.getByTestId("tile-reaction-bob").textContent).toBe("⭐");
  });

  it("leaves with Ctrl+Shift+H and reads out the raised hands with Ctrl+Shift+L (T-382, T-383)", () => {
    const onHangUp = vi.fn();
    const two = { ...snapshot, participants: [{ id: "bob", name: "Bob" }, { id: "ann", name: "Ann" }] };
    const { rerender } = render(<CallView snapshot={two} connection={connection} callId="call-1" permissions={7} onHangUp={onHangUp} />);
    fireEvent.keyDown(window, { code: "KeyL", ctrlKey: true, shiftKey: true });
    expect(screen.getByTestId("hands-said").textContent?.trim()).toBe("No hands are raised");
    rerender(<CallView snapshot={{ ...two, hands: ["ann", "me"] }} connection={connection} callId="call-1" permissions={7} onHangUp={onHangUp} />);
    fireEvent.keyDown(window, { code: "KeyL", ctrlKey: true, shiftKey: true });
    const first = screen.getByTestId("hands-said").textContent;
    expect(first?.trim()).toBe("Hands raised: Ann, You");
    fireEvent.keyDown(window, { code: "KeyL", ctrlKey: true, shiftKey: true });
    expect(screen.getByTestId("hands-said").textContent).not.toBe(first); // said again
    fireEvent.keyDown(window, { code: "KeyH", ctrlKey: true, shiftKey: true });
    expect(onHangUp).toHaveBeenCalledTimes(1);
  });

  it("pauses and resumes my share from the sharing bar (T-851)", () => {
    const { rerender } = render(<CallView snapshot={{ ...snapshot, sharingScreen: true }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Pause sharing" }));
    expect(connection.pauseSharing).toHaveBeenCalledWith(true);
    rerender(<CallView snapshot={{ ...snapshot, sharingScreen: true, sharePaused: true }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.getByText("Sharing is paused: others see the last frame.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Resume sharing" }));
    expect(connection.pauseSharing).toHaveBeenLastCalledWith(false);
  });

  it("moves to the sharing bar with Ctrl+Shift+Space while I share (T-392)", () => {
    render(<CallView snapshot={{ ...snapshot, sharingScreen: true }} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true, shiftKey: true });
    expect(document.activeElement?.closest(".bc-call-presenting-bar")).not.toBeNull();
  });

  it("turns my speaker off and on with Ctrl+Shift+U or the View menu (T-391)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const heard = { ...snapshot, audio: ["a1", "a2"].map((id) => ({ id, kind: "audio" }) as unknown as MediaStreamTrack) };
    render(<CallView snapshot={heard} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const audios = () => [...document.querySelectorAll("audio")].map((a) => a.muted);
    expect(audios()).toEqual([false, false]);
    fireEvent.keyDown(window, { code: "KeyU", ctrlKey: true, shiftKey: true });
    expect(audios()).toEqual([true, true]);
    expect(screen.getByText("Your speaker is off: you don't hear the meeting.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Turn speaker on" }));
    expect(audios()).toEqual([false, false]);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByLabelText("Turn off my speaker"));
    expect(audios()).toEqual([true, true]);
    vi.unstubAllGlobals();
  });

  it("opens the screen picker with Ctrl+Shift+E when I may share and am not sharing yet (T-388)", () => {
    const shareScreen = vi.fn(() => Promise.resolve());
    const mine = { ...connection, shareScreen } as unknown as CallConnection;
    Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { getDisplayMedia: vi.fn() } });
    const { rerender } = render(<CallView snapshot={snapshot} connection={mine} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.keyDown(window, { code: "KeyE", ctrlKey: true, shiftKey: true });
    expect(shareScreen).toHaveBeenCalledTimes(1);
    rerender(<CallView snapshot={{ ...snapshot, sharingScreen: true }} connection={mine} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.keyDown(window, { code: "KeyE", ctrlKey: true, shiftKey: true });
    rerender(<CallView snapshot={snapshot} connection={mine} callId="call-1" permissions={3} onHangUp={() => undefined} />);
    fireEvent.keyDown(window, { code: "KeyE", ctrlKey: true, shiftKey: true });
    expect(shareScreen).toHaveBeenCalledTimes(1);
    delete (navigator as unknown as Record<string, unknown>).mediaDevices;
  });

  it("fills the screen with F11 or from the View menu, and leaves it the same way (T-387)", () => {
    let full: Element | null = null;
    const request = vi.fn(function (this: Element) { full = this; document.dispatchEvent(new Event("fullscreenchange")); return Promise.resolve(); });
    const exit = vi.fn(() => { full = null; document.dispatchEvent(new Event("fullscreenchange")); return Promise.resolve(); });
    Object.defineProperty(document, "fullscreenElement", { configurable: true, get: () => full });
    Object.defineProperty(document, "exitFullscreen", { configurable: true, value: exit });
    Object.defineProperty(HTMLElement.prototype, "requestFullscreen", { configurable: true, value: request });
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.keyDown(window, { code: "F11", key: "F11" });
    expect(request).toHaveBeenCalledTimes(1);
    expect(full).toBe(screen.getByRole("region", { name: "Call" }));
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    const box = screen.getByLabelText("Full screen") as HTMLInputElement;
    expect(box.checked).toBe(true);
    fireEvent.click(box);
    expect(exit).toHaveBeenCalledTimes(1);
    expect(box.checked).toBe(false);
    delete (document as unknown as Record<string, unknown>).fullscreenElement;
    delete (document as unknown as Record<string, unknown>).exitFullscreen;
    delete (HTMLElement.prototype as unknown as Record<string, unknown>).requestFullscreen;
  });

  it("keeps my preferred signers with their video on at the front, marked, in sign language mode (T-498)", async () => {
    const { useSession } = await import("../store/session");
    const before = useSession.getState().settings;
    const signer = "0b7d6c1e-1111-4222-8333-444455556666";
    const nodeId = signer.replace(/-/g, "");
    const people = { ...snapshot, participants: [{ id: "bob", name: "Bob" }, { id: "carl", name: "Carl" }, { id: nodeId, name: "Lan" }],
      states: { bob: { mic: true, camera: true }, carl: { mic: true, camera: true }, [nodeId]: { mic: false, camera: true } } as CallSnapshot["states"] };
    const view = (s: CallSnapshot) => <CallView snapshot={s} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />;
    const { rerender, container } = render(view(people));
    expect(screen.queryByText("Signer")).toBeNull(); // off until turned on
    act(() => useSession.setState({ settings: { ...before!, signLanguage: true, preferredSigners: [signer] } }));
    expect(screen.getByText("Signer")).toBeTruthy();
    expect(container.querySelector(".bc-call-tile")?.classList.contains("bc-call-signer")).toBe(true);
    // With their camera off they are not prioritised.
    rerender(view({ ...people, states: { ...people.states, [nodeId]: { mic: false, camera: false } } }));
    expect(screen.queryByText("Signer")).toBeNull();
    act(() => useSession.setState({ settings: before }));
  });

  it("unmutes while Ctrl+Space is held, and mutes again on letting go (T-381), once turned on in Settings (T-432)", async () => {
    const { useSession } = await import("../store/session");
    const before = useSession.getState().settings;
    const setMic = vi.fn();
    const mine = { ...connection, setMic } as unknown as CallConnection;
    const view = (micOn: boolean, mutedByOthers = false) => <CallView snapshot={{ ...snapshot, micOn, mutedByOthers }} connection={mine} callId="call-1"
      permissions={7} onHangUp={() => undefined} />;
    const { rerender } = render(view(false));
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true });
    expect(setMic).not.toHaveBeenCalled(); // off until turned on
    act(() => useSession.setState({ settings: { ...before, keyboardUnmute: true } }));
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true });
    expect(setMic).toHaveBeenLastCalledWith(true);
    rerender(view(true));
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true, repeat: true });
    expect(setMic).toHaveBeenCalledTimes(1);
    fireEvent.keyUp(window, { code: "Space", key: " ", ctrlKey: true });
    expect(setMic).toHaveBeenLastCalledWith(false);
    rerender(view(false));

    // Not while my microphone is already on, not while typing, not after someone muted me.
    setMic.mockClear();
    rerender(view(true));
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true });
    fireEvent.keyUp(window, { code: "Space", key: " " });
    rerender(view(false));
    const box = document.body.appendChild(document.createElement("textarea"));
    fireEvent.keyDown(box, { code: "Space", key: " ", ctrlKey: true });
    box.remove();
    rerender(view(false, true));
    fireEvent.keyDown(window, { code: "Space", key: " ", ctrlKey: true });
    expect(setMic).not.toHaveBeenCalled();
    act(() => useSession.setState({ settings: before }));
  });

  it("shows my own reaction on my preview too (T-380)", () => {
    class FakeStream { constructor(public readonly tracks: unknown[] = []) {} }
    vi.stubGlobal("MediaStream", FakeStream);
    const mine = { ...connection, localStream: new FakeStream() } as unknown as CallConnection;
    render(<CallView snapshot={{ ...snapshot, cameraOn: true, reactions: [{ key: 1, participant: "me", reaction: "applause" }] }} connection={mine}
      callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-self [data-testid='tile-reaction-me']")?.textContent).toBe("👏");
    vi.unstubAllGlobals();
  });

  it("lowers my raised hand a few seconds after I spoke, unless I keep it raised (T-378)", () => {
    vi.useFakeTimers();
    const setHand = vi.fn();
    const mine = { ...connection, setHand } as unknown as CallConnection;
    const up = { ...snapshot, hands: ["me"], spokeWithHandUp: true };
    const { rerender } = render(<CallView snapshot={up} connection={mine} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.getByText("You spoke, so your hand will be lowered.")).toBeTruthy();
    act(() => { vi.advanceTimersByTime(HAND_LOWER_MS); });
    expect(setHand).toHaveBeenCalledWith(false);

    // Keeping it raised: no lowering, and no notice until the hand goes down and up again.
    setHand.mockClear();
    rerender(<CallView snapshot={{ ...up, hands: [], spokeWithHandUp: false }} connection={mine} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    rerender(<CallView snapshot={up} connection={mine} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Keep it raised" }));
    act(() => { vi.advanceTimersByTime(HAND_LOWER_MS * 2); });
    expect(setHand).not.toHaveBeenCalledWith(false);
    expect(screen.queryByText("You spoke, so your hand will be lowered.")).toBeNull();
    vi.useRealTimers();
  });

  it("puts people with video first when chosen, and remembers it on this device (T-376)", () => {
    localStorage.setItem("bc.call.perPage", "4");
    localStorage.removeItem("bc.call.videoFirst");
    const setView = vi.fn();
    const watching = { ...connection, setView } as unknown as CallConnection;
    const people = { ...snapshot, participants: ["p0", "p1", "p2", "p3", "p4"].map((id) => ({ id, name: id.toUpperCase() })),
      states: { p0: { mic: true, camera: false }, p1: { mic: true, camera: false }, p4: { mic: true, camera: true } } } as unknown as CallSnapshot;
    render(<CallView snapshot={people} connection={watching} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect((setView.mock.lastCall![0] as { tiles: string[] }).tiles).toEqual(["p0", "p1", "p2", "p3"]);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByLabelText("Put people with video first"));
    expect((setView.mock.lastCall![0] as { tiles: string[] }).tiles).toEqual(["p2", "p3", "p4", "p0"]);
    expect(localStorage.getItem("bc.call.videoFirst")).toBe("on");
    fireEvent.click(screen.getByLabelText("Put people with video first"));
    expect(localStorage.getItem("bc.call.videoFirst")).toBeNull();
  });

  it("turns high-fidelity music mode on during the call, but not while my screen's sound is shared (T-500)", () => {
    const setMusicMode = vi.fn(() => Promise.resolve());
    const playing = { ...connection, setMusicMode } as unknown as CallConnection;
    const { rerender } = render(<CallView snapshot={snapshot} connection={playing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByLabelText("High-fidelity music mode"));
    expect(setMusicMode).toHaveBeenCalledWith(true);
    rerender(<CallView snapshot={{ ...snapshot, musicMode: true, sharingSound: true }} connection={playing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    const toggle = screen.getByLabelText("High-fidelity music mode") as HTMLInputElement;
    expect(toggle.checked).toBe(true);
    expect(toggle.disabled).toBe(true);
  });

  describe("a page that follows the window and the people (T-978)", () => {
    const windowOf = (width: number, height: number) => { vi.stubGlobal("innerWidth", width); vi.stubGlobal("innerHeight", height); };
    const people = (count: number, cameras = count) => ({ ...snapshot, participants: Array.from({ length: count }, (_, i) => ({ id: `p${i}`, name: `P${i}` })),
      states: Object.fromEntries(Array.from({ length: count }, (_, i) => [`p${i}`, { mic: true, camera: i >= count - cameras }])) }) as CallSnapshot;
    const show = (given: CallSnapshot) => {
      localStorage.removeItem("bc.call.perPage");
      localStorage.setItem("bc.efficiencyMode", "never");
      Object.defineProperty(navigator, "hardwareConcurrency", { value: 8, configurable: true });
      const useTiles = vi.fn(() => Promise.resolve());
      const setView = vi.fn();
      const growing = { ...connection, useTiles, setView } as unknown as CallConnection;
      const rendered = render(<CallView snapshot={given} connection={growing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
      return { useTiles, last: () => setView.mock.lastCall![0] as { screens: string[]; tiles: string[]; layers: number[] },
        again: (next: CallSnapshot) => rendered.rerender(<CallView snapshot={next} connection={growing} callId="call-1" permissions={7} onHangUp={() => undefined} />) };
    };
    afterEach(() => { localStorage.removeItem("bc.efficiencyMode"); Reflect.deleteProperty(navigator, "hardwareConcurrency"); vi.unstubAllGlobals(); });

    it("shows nine or sixteen on a laptop once there are that many, and leaves small calls as they were", () => {
      windowOf(1366, 768);
      const view = show(people(4));
      expect(view.useTiles).toHaveBeenLastCalledWith(4);
      expect(view.last()).toMatchObject({ layers: [1, 1, 1, 1] });
      view.again(people(7));
      expect(view.useTiles).toHaveBeenLastCalledWith(10);
      expect(view.last()).toMatchObject({ layers: Array(7).fill(0) });
      expect(screen.queryByText("1 / 2")).toBeNull();
      view.again(people(20));
      expect(view.useTiles).toHaveBeenLastCalledWith(17);
      expect(view.last().tiles).toHaveLength(16);
      expect(screen.getByText("1 / 2")).toBeTruthy();
      // A shared screen: back to its place and three people under it, on the slots there are.
      view.again({ ...people(20), sharing: ["p0"] });
      expect(view.last()).toMatchObject({ screens: ["p0"], tiles: ["p0", "p1", "p2"] });
    });

    it("stays at four on a phone, also when more was chosen on it", () => {
      windowOf(375, 812);
      const view = show(people(20));
      expect(view.useTiles).toHaveBeenLastCalledWith(4);
      expect(view.last().tiles).toHaveLength(4);
      fireEvent.click(screen.getByRole("button", { name: "View" }));
      fireEvent.change(screen.getByLabelText("People at a time"), { target: { value: "16" } });
      expect(view.last().tiles).toHaveLength(4);
      expect(view.useTiles).toHaveBeenLastCalledWith(4);
    });

    it("shows forty-nine on a large window, in seven columns, and fewer when the person chooses so", () => {
      windowOf(1920, 1080);
      const view = show(people(60));
      expect(view.useTiles).toHaveBeenLastCalledWith(50);
      expect(view.last().tiles).toHaveLength(49);
      const grid = document.querySelector<HTMLElement>(".bc-call-grid")!;
      expect(grid.dataset.many).toBe("true");
      expect(grid.style.getPropertyValue("--bc-grid-columns")).toBe("7");
      fireEvent.click(screen.getByRole("button", { name: "View" }));
      fireEvent.change(screen.getByLabelText("People at a time"), { target: { value: "9" } });
      expect(view.last().tiles).toHaveLength(9);
      expect(view.last().layers).toEqual(Array(9).fill(1)); // 640 pixels wide: the half layer
      fireEvent.change(screen.getByLabelText("People at a time"), { target: { value: "auto" } });
      expect(localStorage.getItem("bc.call.perPage")).toBeNull();
      expect(view.last().tiles).toHaveLength(49);
    });

    it("opens slots only for cameras that are on, and asks for those first", () => {
      windowOf(1366, 768);
      const view = show(people(12, 5)); // the last five have their camera on
      expect(view.useTiles).toHaveBeenLastCalledWith(10);
      expect(view.last().tiles.slice(0, 5)).toEqual(["p7", "p8", "p9", "p10", "p11"]);
      expect(document.querySelectorAll(".bc-call-grid .bc-call-tile")[0]?.getAttribute("data-participant")).toBe("p0"); // the page itself keeps its order
      view.again(people(12, 3));
      expect(view.useTiles).toHaveBeenLastCalledWith(4);
    });
  });

  it("shows more people at a time when chosen, asking the node for the slots (T-375)", () => {
    localStorage.setItem("bc.call.perPage", "4");
    const useTiles = vi.fn(() => Promise.resolve());
    const growing = { ...connection, useTiles, setView: vi.fn() } as unknown as CallConnection;
    const ten = { ...snapshot, participants: Array.from({ length: 10 }, (_, i) => ({ id: `p${i}`, name: `P${i}` })) };
    render(<CallView snapshot={ten} connection={growing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(useTiles).toHaveBeenLastCalledWith(4);
    expect(screen.getByText("1 / 3")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.change(screen.getByLabelText("People at a time"), { target: { value: "9" } });
    expect(useTiles).toHaveBeenLastCalledWith(10); // nine people and a shared screen
    expect(localStorage.getItem("bc.call.perPage")).toBe("9");
    expect(screen.getByText("1 / 2")).toBeTruthy();
    const view = (growing.setView as ReturnType<typeof vi.fn>).mock.lastCall![0] as { tiles: string[]; layers: number[] };
    expect(view.tiles).toHaveLength(9);
    expect(new Set(view.layers)).toEqual(new Set([0])); // the smallest layer for small tiles
    localStorage.removeItem("bc.call.perPage");
  });

  it("offers the large gallery with ten cameras on and falls back to sixteen without them (T-730)", () => {
    localStorage.removeItem("bc.call.perPage");
    const useTiles = vi.fn(() => Promise.resolve());
    const growing = { ...connection, useTiles, setView: vi.fn() } as unknown as CallConnection;
    const many = { ...snapshot, participants: Array.from({ length: 60 }, (_, i) => ({ id: `p${i}`, name: `P${i}` })) };
    const { rerender } = render(<CallView snapshot={many} connection={growing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.change(screen.getByLabelText("People at a time"), { target: { value: "49" } });
    expect(useTiles).toHaveBeenLastCalledWith(50);
    expect(screen.getByText("1 / 2")).toBeTruthy();
    const dark = { ...many, states: Object.fromEntries(many.participants.map((p) => [p.id, { mic: true, camera: false }])) } as CallSnapshot;
    rerender(<CallView snapshot={dark} connection={growing} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(screen.getByText("1 / 4")).toBeTruthy(); // sixteen to a page
    localStorage.removeItem("bc.call.perPage");
  });

  it("does not offer the large gallery with fewer than ten cameras on (T-730)", () => {
    const few = { ...snapshot, participants: Array.from({ length: 12 }, (_, i) => ({ id: `p${i}`, name: `P${i}` })),
      states: Object.fromEntries(Array.from({ length: 12 }, (_, i) => [`p${i}`, { mic: true, camera: i < 3 }])) } as CallSnapshot;
    render(<CallView snapshot={few} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    expect(screen.queryByRole("option", { name: "Large gallery (49)" })).toBeNull();
  });

  it("turns off incoming video: no camera is asked for, a shared screen still is (T-373)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const track = {} as MediaStreamTrack;
    const people = { ...snapshot, participants: [{ id: "a", name: "A" }, { id: "b", name: "B" }], video: new Map([["a", track]]) };
    const view = connection.setView as ReturnType<typeof vi.fn>;
    const { rerender } = render(<CallView snapshot={people} connection={connection} callId="call-1" permissions={7} onHangUp={() => undefined} />);
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["a", "b"], layers: [1, 1] });
    expect(screen.getByLabelText("A")).toBeTruthy(); // A's camera plays
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Turn off incoming video" }));
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: [], layers: [] });
    expect(document.querySelector("video[aria-label='A']")).toBeNull();

    rerender(<CallView snapshot={{ ...people, sharing: ["b"], video: new Map([["a", track], ["screen:b", track]]) }} connection={connection} callId="call-1"
      permissions={7} onHangUp={() => undefined} />);
    expect(view.mock.lastCall![0]).toMatchObject({ screens: ["b"], tiles: [] });
    fireEvent.click(screen.getByRole("checkbox", { name: "Turn off incoming video" }));
    expect(view.mock.lastCall![0].tiles).toEqual(["a", "b"]);
  });

  it("pages the grid, pins for me, spotlights for everyone, switches layouts and hides my video", () => {
    localStorage.setItem("bc.call.perPage", "4");
    const many = { ...snapshot, participants: ["a", "b", "c", "d", "e"].map((id) => ({ id, name: id.toUpperCase() })), speaker: "c" };
    const view = connection.setView as ReturnType<typeof vi.fn>;
    const { rerender } = render(<CallView snapshot={many} connection={connection} callId="call-1" role={0} permissions={15} onHangUp={() => undefined} />);
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["a", "b", "c", "d"], layers: [1, 1, 1, 1] });
    expect(screen.getByText("1 / 2")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Next page" }));
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["e"], layers: [2] });
    fireEvent.click(screen.getByRole("button", { name: "Previous page" }));

    fireEvent.click(screen.getByRole("button", { name: "Pin D for me" }));
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["d", "a", "b", "c"], layers: [1, 1, 1, 1] });
    fireEvent.click(screen.getByRole("button", { name: "Spotlight A for everyone" }));
    expect(connection.setSpotlight).toHaveBeenCalledWith("a", true);

    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByRole("button", { name: "Speaker" }));
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["d", "a", "b", "c"], layers: [2, 0, 0, 0] });
    rerender(<CallView snapshot={{ ...many, spotlights: ["b"] }} connection={connection} callId="call-1" role={0} permissions={15} onHangUp={() => undefined} />);
    expect(view).toHaveBeenLastCalledWith({ screens: [], tiles: ["b", "d", "a", "c"], layers: [2, 0, 0, 0] });
    expect(screen.getByLabelText("In the spotlight")).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "Hide my video" }));
    expect((screen.getByRole("checkbox", { name: "Hide my video" }) as HTMLInputElement).checked).toBe(true);
    // The strip of small tiles beside the speaker resizes, kept on this device (T-353).
    fireEvent.change(screen.getByRole("slider", { name: "Gallery size" }), { target: { value: "11" } });
    expect((document.querySelector(".bc-call-grid") as HTMLElement).style.getPropertyValue("--bc-call-strip")).toBe("11rem");
    expect(localStorage.getItem("bc.call.strip")).toBe("11");
    // ...or by dragging its top edge (up is taller) and with the arrows on it.
    const edge = screen.getByRole("separator", { name: "Resize the gallery" });
    fireEvent.pointerDown(edge, { clientY: 500 });
    fireEvent.pointerMove(window, { clientY: 468 });
    fireEvent.pointerUp(window);
    expect(edge.getAttribute("aria-valuenow")).toBe("13");
    fireEvent.keyDown(edge, { key: "ArrowDown" });
    expect((document.querySelector(".bc-call-grid") as HTMLElement).style.getPropertyValue("--bc-call-strip")).toBe("12.5rem");
    expect(localStorage.getItem("bc.call.strip")).toBe("12.5");
    localStorage.removeItem("bc.call.strip");
    // "Show gallery at top" (T-676): the strip goes above the speaker, kept on this device; its edge then grows downwards.
    fireEvent.change(screen.getByRole("combobox", { name: "Gallery position" }), { target: { value: "top" } });
    const grid = document.querySelector(".bc-call-grid") as HTMLElement;
    expect(grid.hasAttribute("data-top")).toBe(true);
    expect(grid.style.gridTemplateRows).toBe("repeat(1, auto) minmax(0px, 1fr)");
    expect(localStorage.getItem("bc.call.galleryAt")).toBe("top");
    fireEvent.keyDown(edge, { key: "ArrowDown" });
    expect(edge.getAttribute("aria-valuenow")).toBe("13");
    fireEvent.change(screen.getByRole("combobox", { name: "Gallery position" }), { target: { value: "bottom" } });
    expect(grid.hasAttribute("data-top")).toBe(false);
    expect(localStorage.getItem("bc.call.galleryAt")).toBeNull();
    localStorage.removeItem("bc.call.strip");
    // My own video is mirrored to me unless I turn it off, kept on this device (T-356).
    fireEvent.click(screen.getByRole("checkbox", { name: "Mirror my video" }));
    expect((screen.getByRole("checkbox", { name: "Mirror my video" }) as HTMLInputElement).checked).toBe(false);
    expect(localStorage.getItem("bc.call.mirror")).toBe("0");
    localStorage.removeItem("bc.call.mirror");
  });

  it("fits one person's video to its frame and fills it again, for me only (T-679)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const withVideo = { ...snapshot, participants: [{ id: "bob", name: "Bob" }], video: new Map([["bob", {} as MediaStreamTrack]]) };
    render(<CallView snapshot={withVideo} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    const tile = document.querySelector("[data-participant='bob']") as HTMLElement;
    expect(tile.classList.contains("is-fitted")).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Fit Bob to frame" }));
    expect(tile.classList.contains("is-fitted")).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "Fill frame with Bob" }));
    expect(tile.classList.contains("is-fitted")).toBe(false);
    vi.unstubAllGlobals();
  });

  it("turns my camera and mic off when Windows locks, only when I chose so (T-681)", () => {
    const listeners: ((event: { data: unknown }) => void)[] = [];
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: vi.fn(),
      addEventListener: (_: string, l: (event: { data: unknown }) => void) => listeners.push(l),
      removeEventListener: (_: string, l: (event: { data: unknown }) => void) => listeners.splice(listeners.indexOf(l), 1) } };
    const setMic = vi.fn();
    const setCamera = vi.fn(() => Promise.resolve());
    render(<CallView snapshot={{ ...snapshot, micOn: true, cameraOn: true }} connection={{ ...connection, setMic, setCamera } as unknown as CallConnection}
      callId="call-1" onHangUp={() => undefined} />);
    act(() => listeners.forEach((l) => l({ data: { type: "screenLocked" } })));
    expect(setMic).not.toHaveBeenCalled();
    localStorage.setItem("bc.desktop.lockOff", "on");
    act(() => listeners.forEach((l) => l({ data: { type: "screenLocked" } })));
    expect(setMic).toHaveBeenCalledWith(false);
    expect(setCamera).toHaveBeenCalledWith(false);
    localStorage.removeItem("bc.desktop.lockOff");
    delete (window as unknown as { chrome?: unknown }).chrome;
  });

  it("shows my microphone on Windows' taskbar and does what was chosen there, until I leave (T-1026)", () => {
    vi.useFakeTimers();
    const listeners: ((event: { data: unknown }) => void)[] = [];
    const told: unknown[] = [];
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: (m: string) => told.push(JSON.parse(m)),
      addEventListener: (_: string, l: (event: { data: unknown }) => void) => listeners.push(l),
      removeEventListener: (_: string, l: (event: { data: unknown }) => void) => listeners.splice(listeners.indexOf(l), 1) } };
    const mics = () => told.filter((m) => /^mic/.test((m as { type: string }).type));
    const setMic = vi.fn();
    const { unmount } = render(<CallView snapshot={{ ...snapshot, micOn: true }} connection={{ ...connection, setMic } as unknown as CallConnection}
      callId="call-1" onHangUp={() => undefined} />);
    expect(mics()).toEqual([{ type: "mic", on: true }]);
    act(() => listeners.forEach((l) => l({ data: { type: "mic", on: true } })));
    expect(setMic).not.toHaveBeenCalled();
    act(() => listeners.forEach((l) => l({ data: { type: "mic", on: false } })));
    expect(setMic).toHaveBeenCalledExactlyOnceWith(false);
    act(() => { vi.advanceTimersByTime(600); });
    expect(mics()).toEqual([{ type: "mic", on: true }, { type: "mic", on: true }]);
    act(() => listeners.forEach((l) => l({ data: { type: "mic", on: false } })));
    unmount();
    vi.advanceTimersByTime(600);
    expect(mics().at(-1)).toEqual({ type: "micEnd" });
    vi.useRealTimers();
    delete (window as unknown as { chrome?: unknown }).chrome;
  });

  it("focuses on shared content with no videos, for me only (T-683)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public readonly tracks: unknown[]) {} });
    const track = {} as MediaStreamTrack;
    render(<CallView snapshot={{ ...snapshot, participants: [{ id: "ann", name: "Ann" }, { id: "bob", name: "Bob" }], sharing: ["ann"],
      video: new Map([["screen:ann", track]]) }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    const tiles = () => document.querySelectorAll(".bc-call-grid .bc-call-tile").length;
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByRole("button", { name: "Content" }));
    expect(tiles()).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole("button", { name: "Focus on content" }));
    expect(screen.getByRole("button", { name: "Focus on content" }).getAttribute("aria-pressed")).toBe("true");
    expect(screen.getByRole("button", { name: "Content" }).getAttribute("aria-pressed")).toBe("false");
    expect(tiles()).toBe(0);
    expect(document.querySelector(".bc-call-screen")).not.toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Content" }));
    expect(tiles()).toBeGreaterThan(0);
    vi.unstubAllGlobals();
  });

  it("pins my own video for me: a tile before the others instead of the corner, and nothing more asked of the node (T-1025)", () => {
    localStorage.setItem("bc.call.perPage", "4");
    class FakeStream { constructor(public readonly tracks: unknown[] = []) {} }
    vi.stubGlobal("MediaStream", FakeStream);
    const mine = { ...connection, localStream: new FakeStream() } as unknown as CallConnection;
    const five = { ...snapshot, cameraOn: true, participants: ["a", "b", "c", "d", "e"].map((id) => ({ id, name: id.toUpperCase() })) };
    const { rerender } = render(<CallView snapshot={five} connection={mine} callId="call-1" role={0} permissions={15} onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-self")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Pin my video for me" }));
    expect(document.querySelector(".bc-call-self")).toBeNull();
    expect([...document.querySelectorAll(".bc-call-grid figure")].map((tile) => tile.getAttribute("data-participant"))).toEqual(["me", "a", "b", "c"]);
    expect(connection.setView).toHaveBeenLastCalledWith({ screens: [], tiles: ["a", "b", "c"], layers: [1, 1, 1] });
    // Large in the speaker layout; with my camera off there is nothing to show, and it comes back with it.
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.click(screen.getByRole("button", { name: "Speaker" }));
    expect(document.querySelector(".bc-call-big")?.getAttribute("data-participant")).toBe("me");
    rerender(<CallView snapshot={{ ...five, cameraOn: false }} connection={mine} callId="call-1" role={0} permissions={15} onHangUp={() => undefined} />);
    expect(document.querySelector('[data-participant="me"]')).toBeNull();
    rerender(<CallView snapshot={five} connection={mine} callId="call-1" role={0} permissions={15} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Unpin my video" }));
    expect(document.querySelector(".bc-call-self")).toBeTruthy();
    expect(document.querySelector('[data-participant="me"]')).toBeNull();
    vi.unstubAllGlobals();
  });

  it("lets the one in the spotlight leave it (T-680)", () => {
    const { rerender } = render(<CallView snapshot={{ ...snapshot, spotlights: ["bob"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Exit spotlight" })).toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, spotlights: ["me"] }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Exit spotlight" }));
    expect(connection.setSpotlight).toHaveBeenLastCalledWith("me", false);
  });

  it("opens the sound and video dropdowns beside Mic and Camera, one at a time (T-678)", async () => {
    const useMicrophone = vi.fn(() => Promise.resolve());
    vi.stubGlobal("navigator", { ...navigator, mediaDevices: { enumerateDevices: vi.fn().mockResolvedValue([
      { kind: "audioinput", deviceId: "mic-2", label: "Headset mic" }]) } });
    render(<CallView snapshot={snapshot} connection={{ ...connection, useMicrophone } as unknown as CallConnection} callId="call-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Sound settings" }));
    await screen.findByRole("option", { name: "Headset mic" });
    fireEvent.change(screen.getByLabelText("Microphone"), { target: { value: "mic-2" } });
    expect(useMicrophone).toHaveBeenCalledWith("mic-2");
    fireEvent.click(screen.getByRole("button", { name: "Video settings" }));
    expect(screen.queryByRole("dialog", { name: "Sound settings" })).toBeNull();
    expect(screen.getByRole("dialog", { name: "Video settings" })).toBeTruthy();
    vi.unstubAllGlobals();
    localStorage.clear();
  });

  it("no longer calls the connection good while it is lost (BUG-348)", () => {
    const { rerender } = render(<CallView snapshot={{ ...snapshot, quality: "good" }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-quality-good")).not.toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, quality: "good", state: "reconnecting" }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(document.querySelector(".bc-call-quality")?.className).toContain("bc-call-quality-poor");
  });

  it("shows my connection's quality, that I am talking into a muted mic, and a device that stopped", () => {
    const { rerender } = render(<CallView snapshot={{ ...snapshot, quality: "good" }} connection={connection} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByLabelText("Connection: good")).toBeTruthy();
    rerender(<CallView snapshot={{ ...snapshot, quality: "poor", micOn: false, talkingWhileMuted: true, deviceProblem: "camera" }} connection={connection}
      callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByLabelText("Connection: poor").textContent).toContain("poor");
    expect(screen.getByText("You're muted. Unmute to be heard (Ctrl+Shift+M).")).toBeTruthy();
    expect(screen.getByRole("alert").textContent).toBe("Your camera stopped working. Check it or choose another.");
  });

  it("frames my screen while I share it with a stop button, and lets viewers zoom someone's screen", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const track = {} as MediaStreamTrack;
    const { rerender } = render(<CallView snapshot={{ ...snapshot, sharingScreen: true, sharingSound: true }} connection={connection} callId="call-1"
      onHangUp={() => undefined} />);
    expect(screen.getByText("You're sharing your screen and its sound")).toBeTruthy();
    // No sound from the browser: nothing to switch (T-734).
    expect(screen.queryByRole("button", { name: "Include sound" })).toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, sharingScreen: true, sharingSound: true, canShareSound: true }} connection={connection} callId="call-1"
      onHangUp={() => undefined} />);
    const sound = screen.getByRole("button", { name: "Include sound" });
    expect(sound.getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(sound);
    expect(connection.setShareSound).toHaveBeenCalledWith(false);
    fireEvent.click(screen.getAllByRole("button", { name: "Stop sharing" })[0]!);
    expect(connection.stopSharing).toHaveBeenCalled();

    rerender(<CallView snapshot={{ ...snapshot, sharing: ["bob"], video: new Map([["screen:bob", track]]) }} connection={connection} callId="call-1"
      onHangUp={() => undefined} />);
    expect(screen.queryByText("You're sharing your screen and its sound")).toBeNull();
    const zoomIn = screen.getByRole("button", { name: "Zoom in" });
    fireEvent.click(zoomIn);
    fireEvent.click(zoomIn);
    expect(screen.getByText("200%")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Fit" }));
    expect(screen.getByText("100%")).toBeTruthy();

    // The divider under the shared screen resizes it (T-321): arrow keys in steps, within limits; a double-click resets.
    const divider = screen.getByRole("separator");
    expect(divider.getAttribute("aria-valuenow")).toBe("60");
    fireEvent.keyDown(divider, { key: "ArrowDown" });
    expect(divider.getAttribute("aria-valuenow")).toBe("65");
    expect((document.querySelector(".bc-call-screen") as HTMLElement).style.blockSize).toBe("65vh");
    fireEvent.keyDown(divider, { key: "Home" });
    expect(divider.getAttribute("aria-valuenow")).toBe("25");
    fireEvent.doubleClick(divider);
    expect((document.querySelector(".bc-call-screen") as HTMLElement).style.blockSize).toBe("");

    // Beside the shared content on the right (T-682), kept on this device; no divider then.
    const callRoot = document.querySelector(".bc-call") as HTMLElement;
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    fireEvent.change(screen.getByRole("combobox", { name: "Gallery position" }), { target: { value: "side" } });
    expect(callRoot.hasAttribute("data-gallery-side")).toBe(true);
    expect(localStorage.getItem("bc.call.galleryAt")).toBe("side");
    expect(screen.getAllByRole("separator").map((edge) => edge.getAttribute("aria-label"))).toEqual(["Gallery width"]);
    // Its edge widens it towards the content (T-689), the same size as the strip's, kept on this device.
    const edge = screen.getByRole("separator", { name: "Gallery width" });
    const before = Number(edge.getAttribute("aria-valuenow"));
    fireEvent.keyDown(edge, { key: "ArrowLeft" });
    expect(Number(screen.getByRole("separator", { name: "Gallery width" }).getAttribute("aria-valuenow"))).toBe(before + 0.5);
    expect(localStorage.getItem("bc.call.strip")).toBe(String(before + 0.5));
    fireEvent.keyDown(screen.getByRole("separator", { name: "Gallery width" }), { key: "ArrowRight" });
    fireEvent.change(screen.getByRole("combobox", { name: "Gallery position" }), { target: { value: "bottom" } });
    expect(callRoot.hasAttribute("data-gallery-side")).toBe(false);
    expect(screen.queryByRole("separator", { name: "Gallery width" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    // The videos swap into the middle (T-677); selecting the small content brings it back; a new sharing starts unswapped.
    const root = document.querySelector(".bc-call") as HTMLElement;
    fireEvent.click(screen.getByRole("button", { name: "Videos in the middle" }));
    expect(root.hasAttribute("data-swapped")).toBe(true);
    expect(screen.queryByRole("separator")).toBeNull();
    expect(screen.queryByRole("button", { name: "Zoom in" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Bring the shared content back to the middle" }));
    expect(root.hasAttribute("data-swapped")).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Videos in the middle" }));
    rerender(<CallView snapshot={{ ...snapshot, sharing: ["ann"], video: new Map([["screen:ann", track]]) }} connection={connection} callId="call-1"
      onHangUp={() => undefined} />);
    expect(root.hasAttribute("data-swapped")).toBe(false);
    vi.unstubAllGlobals();
  });

  it("gives a co-organiser the organiser's controls in the room", () => {
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" role={3} permissions={31} onHangUp={() => undefined} />);
    expect(screen.getByText("You're a co-organiser")).toBeTruthy();
    expect(screen.getByRole("button", { name: "End the meeting for everyone" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Spotlight Bob for everyone" })).toBeTruthy();
  });

  it("lets the person sharing allow marks, and others draw on the shared screen (T-366)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const marking = { ...connection, annotate: vi.fn(), mark: vi.fn(), clearMarks: vi.fn(), localScreen: null } as unknown as CallConnection;
    const { rerender } = render(<CallView snapshot={{ ...snapshot, sharingScreen: true }} connection={marking} callId="call-1" permissions={31 | 2048} onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "Let others mark my screen" }));
    expect(marking.annotate).toHaveBeenCalledWith(true);

    // Watching Bob's screen once he allows marks: his strokes show, a pen is chosen, a press-and-drag sends one stroke.
    const track = { getSettings: () => ({ width: 1600, height: 900 }) } as unknown as MediaStreamTrack;
    rerender(<CallView snapshot={{ ...snapshot, sharing: ["bob"], video: new Map([["screen:bob", track]]), annotation: "bob",
      marks: [{ participant: "bob", id: "m1", color: 0, points: [0, 0, 10000, 10000] }] }} connection={marking} callId="call-1" permissions={23 | 2048} onHangUp={() => undefined} />);
    const surface = screen.getByRole("img", { name: "Draw on the shared screen" });
    expect(surface.querySelectorAll("polyline")).toHaveLength(1);
    expect(screen.queryByRole("button", { name: "Clear marks" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Pen 2" }));
    surface.getBoundingClientRect = () => ({ left: 0, top: 0, width: 200, height: 100, right: 200, bottom: 100, x: 0, y: 0, toJSON: () => ({}) });
    fireEvent.pointerDown(surface, { clientX: 20, clientY: 10, pointerId: 1 });
    fireEvent.pointerMove(surface, { clientX: 100, clientY: 50, pointerId: 1 });
    fireEvent.pointerMove(surface, { clientX: 100.2, clientY: 50, pointerId: 1 });
    fireEvent.pointerUp(surface, { clientX: 100, clientY: 50, pointerId: 1 });
    expect(marking.mark).toHaveBeenCalledWith(expect.any(String), 1, [1000, 1000, 5000, 5000]);

    // Annotations off by my meeting policy (T-640): the marks show, nothing to draw with, and my own screen offers no marking.
    rerender(<CallView snapshot={{ ...snapshot, sharing: ["bob"], video: new Map([["screen:bob", track]]), annotation: "bob",
      marks: [{ participant: "bob", id: "m1", color: 0, points: [0, 0, 10000, 10000] }] }} connection={marking} callId="call-1" permissions={23} onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Pen 2" })).toBeNull();
    rerender(<CallView snapshot={{ ...snapshot, sharingScreen: true }} connection={marking} callId="call-1" permissions={31} onHangUp={() => undefined} />);
    expect(screen.queryByRole("button", { name: "Let others mark my screen" })).toBeNull();

    // Without the right to react there is nothing to draw with; the marks still show.
    rerender(<CallView snapshot={{ ...snapshot, sharing: ["bob"], video: new Map([["screen:bob", track]]), annotation: "bob",
      marks: [{ participant: "bob", id: "m1", color: 0, points: [0, 0, 10000, 10000] }] }} connection={marking} callId="call-1" permissions={1} onHangUp={() => undefined} />);
    expect(screen.queryByRole("img", { name: "Draw on the shared screen" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Pen 1" })).toBeNull();
  });

  it("shows the person sharing their own screen with the marks, and lets them clear or stop (T-366)", () => {
    vi.stubGlobal("MediaStream", class { constructor(public tracks: unknown[]) {} });
    const own = { getSettings: () => ({ width: 1280, height: 720 }) } as unknown as MediaStreamTrack;
    const marking = { ...connection, annotate: vi.fn(), mark: vi.fn(), clearMarks: vi.fn(), localScreen: own } as unknown as CallConnection;
    render(<CallView snapshot={{ ...snapshot, sharingScreen: true, annotation: "me", marks: [{ participant: "ann", id: "a1", color: 3, points: [1, 1, 2, 2] }] }}
      connection={marking} callId="call-1" permissions={31 | 2048} onHangUp={() => undefined} />);
    expect(screen.getAllByText("Your shared screen").length).toBeGreaterThan(0);
    fireEvent.click(screen.getByRole("button", { name: "Clear marks" }));
    expect(marking.clearMarks).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Stop marks" }));
    expect(marking.annotate).toHaveBeenCalledWith(false);
  });

  it("marks the chat button when someone writes while the chat is closed (T-930)", () => {
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" conversationId="conv-1" me="me" onHangUp={() => undefined} />);
    const write = (conversationId: string, senderId: string) => act(() => heard.forEach((h) => h({ type: "chat.message.created", payload: { conversationId, message: { id: "x", senderId, preview: "" } } })));
    write("conv-1", "me");
    write("other", "an");
    expect(screen.queryByRole("button", { name: "Chat, new messages" })).toBeNull();
    write("conv-1", "an");
    expect(screen.getByRole("button", { name: "Chat, new messages" })).toBeTruthy();
  });

  it("turns chat bubbles off on this device from the View menu (T-367)", () => {
    localStorage.removeItem("bc.call.bubbles");
    const { unmount } = render(<CallView snapshot={snapshot} connection={connection} callId="call-1" conversationId="conv-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    const off = screen.getByRole("checkbox", { name: "Don't show chat bubbles" }) as HTMLInputElement;
    expect(off.checked).toBe(false);
    fireEvent.click(off);
    expect(localStorage.getItem("bc.call.bubbles")).toBe("off");
    unmount();
    render(<CallView snapshot={snapshot} connection={connection} callId="call-1" conversationId="conv-1" onHangUp={() => undefined} />);
    fireEvent.click(screen.getByRole("button", { name: "View" }));
    const again = screen.getByRole("checkbox", { name: "Don't show chat bubbles" }) as HTMLInputElement;
    expect(again.checked).toBe(true);
    fireEvent.click(again);
    expect(localStorage.getItem("bc.call.bubbles")).toBeNull();
  });

  it("says why my microphone or camera did not open, and tries them again (BUG-335)", () => {
    const mine = { ...connection, setMic: vi.fn(), setCamera: vi.fn(() => Promise.resolve()), dismissTrouble: vi.fn() } as unknown as CallConnection;
    const { rerender } = render(<CallView snapshot={{ ...snapshot, micOn: false, micTrouble: "refused" }} connection={mine} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("alert").textContent).toContain("doesn't let this site use your microphone");
    expect(screen.getByRole("alert").textContent).toContain("beside the site's address");
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(mine.setMic).toHaveBeenCalledWith(true);
    expect(mine.setCamera).not.toHaveBeenCalled();
    rerender(<CallView snapshot={{ ...snapshot, cameraTrouble: "busy" }} connection={mine} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.getByRole("alert").textContent).not.toContain("beside the site's address");
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(mine.setCamera).toHaveBeenCalledWith(true);
    fireEvent.click(within(screen.getByRole("alert")).getByRole("button", { name: "Close" }));
    expect(mine.dismissTrouble).toHaveBeenCalled();
    rerender(<CallView snapshot={snapshot} connection={mine} callId="call-1" onHangUp={() => undefined} />);
    expect(screen.queryByRole("alert")).toBeNull();
  });
});
