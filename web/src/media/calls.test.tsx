import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import { applyActiveLayers, mixAudio, slotSsrcsByMid } from "./callConnection";
import { callDuration } from "./duration";

const handlers = new Set<(event: { type: string; payload: unknown }) => void>();
const connectedHandlers = new Set<() => void>();
vi.mock("../realtime/gateway", () => ({
  onEvent: (handler: (event: { type: string; payload: unknown }) => void) => { handlers.add(handler); return () => handlers.delete(handler); },
  onConnected: (handler: () => void) => { connectedHandlers.add(handler); return () => connectedHandlers.delete(handler); },
}));
const history = vi.fn();
const decline = vi.fn((_callId: string) => Promise.resolve({}));
const ticket = vi.fn((_callId: string) => Promise.reject(new Error("no node in this test")));
const getCall = vi.fn();
vi.mock("../api/calls", async (original) => ({
  ...(await original<typeof import("../api/calls")>()),
  callsApi: { decline: (id: string) => decline(id), start: vi.fn(), ticket: (id: string) => ticket(id), get: (id: string) => getCall(id),
    history: (before?: string, limit?: number) => history(before, limit) },
}));
vi.mock("./ringtone", () => ({ startRing: () => () => undefined }));
const preview = vi.fn((_meetingId: string): Promise<unknown> => Promise.reject(new Error("not live")));
vi.mock("../api/townhalls", () => ({ townHallsApi: { preview: (id: string) => preview(id) } }));
const sendMessage = vi.fn((_chat: string, _clientId: string, _text: string) => Promise.resolve({}));
vi.mock("../api/client", () => ({ api: { sendMessage: (c: string, id: string, text: string) => sendMessage(c, id, text) } }));

const { CallProvider, useCalls } = await import("./CallProvider");

function emit(type: string, payload: unknown) {
  act(() => handlers.forEach((handler) => handler({ type, payload })));
}

const call = (state = 0, myResponse = 0) => ({
  id: "c1", conversationId: "chat1", video: true, state, startedBy: "alice", startedAt: "2026-11-30T08:00:00Z", answeredAt: null, endedAt: null,
  participants: [{ userId: "alice", response: 1, joinedAt: null }, { userId: "me", response: myResponse, joinedAt: null }],
});

describe("calls on the web", () => {
  beforeEach(() => { cleanup(); handlers.clear(); connectedHandlers.clear(); decline.mockClear(); sendMessage.mockClear(); });

  it("finds the slot SSRC of every section of the node's answer", () => {
    const sdp = ["v=0", "m=audio 9 UDP/TLS/RTP/SAVPF 111", "a=mid:0", "a=ssrc:1111 cname:bluechat", "a=ssrc:1111 msid:x y",
      "m=video 9 UDP/TLS/RTP/SAVPF 96 97", "a=mid:1", "a=ssrc-group:FID 2222 3333", "a=ssrc:2222 cname:bluechat", "a=ssrc:3333 cname:bluechat",
      "m=video 9 UDP/TLS/RTP/SAVPF 96", "a=mid:2"].join("\r\n");
    expect([...slotSsrcsByMid(sdp)]).toEqual([["0", 1111], ["1", 2222]]);
  });

  it("previews a live town hall with its own attendee ticket, not mine, and says when it cannot (T-660)", async () => {
    function Preview() {
      const { previewAsAttendee } = useCalls();
      return <button type="button" onClick={() => void previewAsAttendee("m1")}>preview</button>;
    }
    render(<CallProvider me="me"><Preview /></CallProvider>);
    fireEvent.click(screen.getByRole("button", { name: "preview" }));
    expect(await screen.findByText(/The town hall has to be live/)).toBeTruthy();
    ticket.mockClear();
    preview.mockResolvedValue({ callId: "c1", ticket: "t", signalUrl: "ws://node", participant: "p1", expiresAt: "", role: 2, permissions: 8, meetingId: "m1" });
    getCall.mockResolvedValue(call(1, 1));
    fireEvent.click(screen.getByRole("button", { name: "preview" }));
    await waitFor(() => expect(getCall).toHaveBeenCalledWith("c1"));
    await waitFor(() => expect(preview).toHaveBeenCalledTimes(3));
    expect(ticket).not.toHaveBeenCalled();
  });

  it("declines with a message into the chat the call came from", async () => {
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    emit("call.ringing", { call: call(), callerName: "Alice" });
    fireEvent.click(screen.getByRole("button", { name: "Reply with a message" }));
    fireEvent.click(screen.getByRole("button", { name: "I'm in a meeting." }));
    expect(screen.queryByRole("alertdialog")).toBeNull();
    await waitFor(() => expect(sendMessage).toHaveBeenCalledWith("chat1", expect.any(String), "I'm in a meeting."));
    expect(decline).toHaveBeenCalledWith("c1");

    emit("call.ringing", { call: call(), callerName: "Alice" });
    fireEvent.click(screen.getByRole("button", { name: "Reply with a message" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Write a message" }), { target: { value: "  Five minutes  " } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(sendMessage).toHaveBeenLastCalledWith("chat1", expect.any(String), "Five minutes"));
  });

  it("mixes the shared screen's sound with the microphone into one track and closes the mix", () => {
    const connected: unknown[] = [];
    const out = { stop: vi.fn() } as unknown as MediaStreamTrack;
    const close = vi.fn(() => Promise.resolve());
    class FakeContext {
      createMediaStreamDestination() { return { stream: { getAudioTracks: () => [out] } }; }
      createMediaStreamSource(stream: MediaStream) { return { connect: (to: unknown) => connected.push([stream, to]) }; }
      close = close;
    }
    vi.stubGlobal("MediaStream", class { constructor(public tracks: MediaStreamTrack[]) {} });
    const mic = { kind: "audio" } as MediaStreamTrack;
    const system = { kind: "audio" } as MediaStreamTrack;
    const mix = mixAudio([mic, system], FakeContext as unknown as typeof AudioContext);
    expect(mix.track).toBe(out);
    expect(connected).toHaveLength(2);
    mix.close();
    expect(out.stop).toHaveBeenCalled();
    expect(close).toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  it("joins the call a notification's Answer opened, and says when it has already ended", async () => {
    const id = "01a22bc0-afb8-7626-8d95-922fc7a85dbf";
    window.history.replaceState(null, "", `/calls?answer=${id}`);
    getCall.mockResolvedValueOnce(call(0));
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    await waitFor(() => expect(ticket).toHaveBeenCalledWith("c1"));
    expect(getCall).toHaveBeenCalledWith(id);
    expect(window.location.search).toBe("");
    cleanup();

    window.history.replaceState(null, "", `/calls?answer=${id}`);
    getCall.mockResolvedValueOnce(call(2));
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    expect(await screen.findByText("That call has ended.")).toBeTruthy();
  });

  it("turns off the simulcast layers nobody watches and leaves the rest", async () => {
    const encodings = [{ rid: "q", active: true }, { rid: "h", active: true }, { rid: "f", active: true }];
    const setParameters = vi.fn(() => Promise.resolve());
    const sender = { getParameters: () => ({ encodings }), setParameters } as unknown as RTCRtpSender;
    await applyActiveLayers(sender, [true, false, false]);
    expect(encodings.map((e) => e.active)).toEqual([true, false, false]);
    expect(setParameters).toHaveBeenCalledTimes(1);
    await applyActiveLayers(sender, [true, false, false]);
    expect(setParameters).toHaveBeenCalledTimes(1);
    await applyActiveLayers(sender, [true, true, true]);
    expect(encodings.map((e) => e.active)).toEqual([true, true, true]);
  });

  it("rings for a call that started while the tab was not connected, once it connects", async () => {
    window.history.replaceState(null, "", "/chat");
    history.mockResolvedValue([
      { callId: "old", state: 2, outgoing: false, myResponse: 3, others: [{ userId: "alice", displayName: "Alice" }] },
      { callId: "c1", state: 0, outgoing: false, myResponse: 0, others: [{ userId: "alice", displayName: "Alice" }] },
    ]);
    getCall.mockResolvedValue(call());
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    act(() => connectedHandlers.forEach((h) => h()));
    expect((await screen.findByRole("alertdialog")).textContent).toContain("Alice is video calling you");
    expect(history).toHaveBeenCalledWith(undefined, 5);
  });

  it("writes call lengths as m:ss or h:mm:ss", () => {
    expect(callDuration(0)).toBe("0:00");
    expect(callDuration(65)).toBe("1:05");
    expect(callDuration(3725)).toBe("1:02:05");
  });

  it("rings for someone else's call, stops when answered on another device, and declines", () => {
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    emit("call.ringing", { call: { ...call(), startedBy: "me" }, callerName: "Me" });
    expect(screen.queryByRole("alertdialog")).toBeNull();

    emit("call.ringing", { call: call(), callerName: "Alice" });
    expect(screen.getByRole("alertdialog").textContent).toContain("Alice is video calling you");
    emit("call.changed", { call: call(1, 1) });
    expect(screen.queryByRole("alertdialog")).toBeNull();

    emit("call.ringing", { call: call(), callerName: "Alice" });
    fireEvent.click(screen.getByRole("button", { name: "Decline" }));
    expect(decline).toHaveBeenCalledWith("c1");
    expect(screen.queryByRole("alertdialog")).toBeNull();

    emit("call.ringing", { call: call(), callerName: "Alice" });
    emit("call.ended", { callId: "c1", how: "call.missed" });
    expect(screen.queryByRole("alertdialog")).toBeNull();
  });

  it("waits in a meeting's lobby, asks again once let in, and says when turned away", async () => {
    const { ApiError } = await import("../api/errors");
    ticket.mockImplementation(() => Promise.reject(new ApiError(409, "call_in_lobby", "lobby")));
    render(<CallProvider me="me"><p>app</p></CallProvider>);
    emit("call.ringing", { call: call(), callerName: "Alice" });
    fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    expect(await screen.findByRole("region", { name: "You're waiting to be let in" })).toBeTruthy();
    expect(ticket).toHaveBeenCalledTimes(1);

    emit("call.changed", { call: call(1, 5) });
    await waitFor(() => expect(ticket).toHaveBeenCalledTimes(2));
    emit("call.changed", { call: call(1, 6) });
    expect(await screen.findByText("You weren't let into the meeting.")).toBeTruthy();
    expect(screen.queryByRole("region", { name: "You're waiting to be let in" })).toBeNull();

    // Leaving the lobby tells the server (off the organiser's list).
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    emit("call.ringing", { call: call(), callerName: "Alice" });
    fireEvent.click(screen.getByRole("button", { name: "Answer" }));
    fireEvent.click(await screen.findByRole("button", { name: "Leave" }));
    expect(decline).toHaveBeenCalledWith("c1");
    ticket.mockImplementation(() => Promise.reject(new Error("no node in this test")));
  });
});
