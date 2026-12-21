import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../i18n";

Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
const { vm } = vi.hoisted(() => ({ vm: { leave: vi.fn().mockResolvedValue(undefined), mine: vi.fn(), audioUrl: vi.fn().mockResolvedValue("blob:vm"),
  mark: vi.fn().mockResolvedValue(undefined), remove: vi.fn().mockResolvedValue(undefined), target: vi.fn(),
  calleeGreetingUrl: vi.fn().mockResolvedValue("blob:greeting"), greetingUrl: vi.fn(), saveGreeting: vi.fn().mockResolvedValue(undefined),
  removeGreeting: vi.fn().mockResolvedValue(undefined) } }));
vi.mock("../api/voicemail", () => ({ voicemailApi: vm }));
const start = vi.fn(() => Promise.resolve());
vi.mock("./CallProvider", () => ({ useCalls: () => ({ start, inCall: false }) }));
vi.mock("../realtime/gateway", () => ({ onEvent: () => () => undefined }));

/** A recorder that hands over one chunk when stopped. */
class FakeRecorder {
  state = "inactive"; mimeType = "audio/webm"; ondataavailable: ((event: { data: Blob }) => void) | null = null; onstop: (() => void) | null = null;
  constructor(public stream: MediaStream) {}
  start() { this.state = "recording"; }
  stop() { this.state = "inactive"; this.ondataavailable?.({ data: new Blob(["x"], { type: "audio/webm" }) }); this.onstop?.(); }
}
const stopTrack = vi.fn();
beforeEach(() => {
  vi.stubGlobal("MediaRecorder", FakeRecorder);
  Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: { getUserMedia: vi.fn().mockResolvedValue({ getTracks: () => [{ stop: stopTrack }] }) } });
  URL.createObjectURL = vi.fn(() => "blob:take");
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => { cleanup(); vi.clearAllMocks(); vi.unstubAllGlobals(); });

const { LeaveVoicemail } = await import("./LeaveVoicemail");
const { Voicemails } = await import("../modules/calls/CallsPage");
const { VoicemailGreetingCard } = await import("../modules/settings/VoicemailGreetingCard");

describe("voicemail (T-760)", () => {
  it("records a message for the person who did not answer, plays it back and sends it", async () => {
    const onClose = vi.fn();
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180 }} onClose={onClose} />);
    expect(await screen.findByText("Leave a voicemail for Binh")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Record" }));
    fireEvent.click(await screen.findByRole("button", { name: "Stop recording" }));
    expect(await screen.findByLabelText("Your voicemail")).toBeTruthy();
    expect(stopTrack).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Send voicemail" }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(vm.leave).toHaveBeenCalledWith("c1", expect.any(Blob), 1);
  });

  it("closes without sending anything on No thanks", async () => {
    const onClose = vi.fn();
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180 }} onClose={onClose} />);
    fireEvent.click(await screen.findByRole("button", { name: "No thanks" }));
    expect(onClose).toHaveBeenCalled();
    expect(vm.leave).not.toHaveBeenCalled();
  });

  it("lists the caller, length, date and time; plays (marking it heard), calls back, marks new again and deletes", async () => {
    vm.mine.mockResolvedValue([
      { id: "v1", callerId: "a", callerName: "An", conversationId: "chat-a", durationSeconds: 75, receivedAt: "2026-12-20T09:30:00Z", read: false },
      { id: "v2", callerId: "b", callerName: "Binh", conversationId: "chat-b", durationSeconds: 8, receivedAt: "2026-12-19T15:00:00Z", read: true }]);
    render(<QueryClientProvider client={new QueryClient()}><Voicemails canCall /></QueryClientProvider>);
    const section = await screen.findByRole("region", { name: /Voicemail/ });
    expect(section.textContent).toContain("(1 new)");
    const [first, second] = within(section).getAllByRole("listitem") as [HTMLElement, HTMLElement];
    expect(first.className).toContain("bc-voicemail-new");
    expect(first.textContent).toContain("An");
    expect(first.querySelector("time")?.getAttribute("dateTime")).toBe("2026-12-20T09:30:00Z");
    expect(second.className).not.toContain("bc-voicemail-new");
    fireEvent.click(within(first).getByRole("button", { name: "Play voicemail from An" }));
    expect((await screen.findByLabelText("Voicemail from An")).getAttribute("src")).toBe("blob:vm");
    await waitFor(() => expect(vm.mark).toHaveBeenCalledWith("v1", true));
    fireEvent.click(within(first).getByRole("button", { name: "Call An back" }));
    expect(start).toHaveBeenCalledWith("chat-a", false);
    fireEvent.click(within(second).getByRole("button", { name: "Mark voicemail from Binh as new" }));
    await waitFor(() => expect(vm.mark).toHaveBeenCalledWith("v2", false));
    fireEvent.click(within(second).getByRole("button", { name: "Delete voicemail from Binh" }));
    await waitFor(() => expect(vm.remove).toHaveBeenCalledWith("v2"));
  });

  it("plays the greeting of the person called before recording (T-761)", async () => {
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180, greeting: true }} onClose={vi.fn()} />);
    expect((await screen.findByLabelText("Binh's greeting")).getAttribute("src")).toBe("blob:greeting");
    expect(vm.calleeGreetingUrl).toHaveBeenCalledWith("c1");
  });

  it("records, saves and deletes my own greeting in Settings (T-761)", async () => {
    vm.greetingUrl.mockResolvedValueOnce(null).mockResolvedValueOnce("blob:saved");
    render(<VoicemailGreetingCard />);
    fireEvent.click(await screen.findByRole("button", { name: "Record a greeting" }));
    fireEvent.click(await screen.findByRole("button", { name: "Stop recording" }));
    fireEvent.click(await screen.findByRole("button", { name: "Save greeting" }));
    await waitFor(() => expect(vm.saveGreeting).toHaveBeenCalledWith(expect.any(Blob)));
    expect((await screen.findByLabelText("Your greeting")).getAttribute("src")).toBe("blob:saved");
    fireEvent.click(screen.getByRole("button", { name: "Delete greeting" }));
    await waitFor(() => expect(vm.removeGreeting).toHaveBeenCalled());
    expect(await screen.findByRole("button", { name: "Record a greeting" })).toBeTruthy();
  });

  it("shows and reads aloud a typed greeting, and saves typed greetings in settings (T-772)", async () => {
    const spoken: string[] = [];
    vi.stubGlobal("SpeechSynthesisUtterance", class { constructor(public text: string) {} });
    vi.stubGlobal("speechSynthesis", { speak: (u: { text: string }) => spoken.push(u.text), cancel: vi.fn() });
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180, greetingText: "Binh is away until Monday." }}
      onClose={() => undefined} />);
    expect(await screen.findByText("Binh is away until Monday.")).toBeTruthy();
    expect(spoken).toEqual(["Binh is away until Monday."]);
    cleanup();
    const { TypedGreetingsCard } = await import("../modules/settings/TypedGreetingsCard");
    const apply = vi.fn();
    render(<TypedGreetingsCard settings={{} as never} apply={apply} />);
    const box = screen.getByLabelText("Greeting read to callers");
    fireEvent.change(box, { target: { value: "Leave a message." } });
    fireEvent.blur(box);
    expect(apply).toHaveBeenCalledWith({ voicemailGreetingText: "Leave a message." });
    expect(screen.getByTitle("Play while I am out of office")).toBeTruthy();
  });

  it("reads the default greeting in the language they chose when they have none of their own (T-848)", async () => {
    const spoken: { text: string; lang?: string }[] = [];
    vi.stubGlobal("SpeechSynthesisUtterance", class { lang?: string; constructor(public text: string) {} });
    vi.stubGlobal("speechSynthesis", { speak: (u: { text: string; lang?: string }) => spoken.push(u), cancel: vi.fn() });
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180, greetingLanguage: "vi" }}
      onClose={() => undefined} />);
    const text = "Binh hiện không nghe máy được. Vui lòng để lại lời nhắn.";
    expect(await screen.findByText(text)).toBeTruthy();
    expect(spoken).toEqual([expect.objectContaining({ text, lang: "vi" })]);
    cleanup();
    // A recorded greeting plays instead.
    spoken.length = 0;
    render(<LeaveVoicemail callId="c1" target={{ recipientId: "b", recipientName: "Binh", maxSeconds: 180, greeting: true, greetingLanguage: "vi" }}
      onClose={() => undefined} />);
    expect(screen.queryByText(text)).toBeNull();
    expect(spoken).toEqual([]);
    cleanup();
    const { TypedGreetingsCard } = await import("../modules/settings/TypedGreetingsCard");
    const apply = vi.fn();
    render(<TypedGreetingsCard settings={{} as never} apply={apply} />);
    expect(screen.getByLabelText("Default greeting language")).toBeTruthy();
  });

  it("follows their call answer rule (T-849)", async () => {
    const base = { recipientId: "b", recipientName: "Binh", maxSeconds: 180 };
    // Greeting, then the call ends: nothing to record.
    render(<LeaveVoicemail callId="c1" target={{ ...base, answerRule: "greetingThenEnd" }} onClose={() => undefined} />);
    expect(screen.getByText("The call ends here: they don't take messages.")).toBeTruthy();
    expect(screen.getByText("Binh isn't available. Please leave a message.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Record" })).toBeNull();
    cleanup();
    // Record or be transferred.
    const onTransfer = vi.fn(); const onClose = vi.fn();
    render(<LeaveVoicemail callId="c1" target={{ ...base, answerRule: "recordOrTransfer", transferToId: "c", transferToName: "Chi" }}
      onClose={onClose} onTransfer={onTransfer} />);
    expect(screen.getByRole("button", { name: "Record" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Transfer to Chi" }));
    expect(onTransfer).toHaveBeenCalledWith("c");
    expect(onClose).toHaveBeenCalled();
    cleanup();
    // Transfer: straight to that person.
    const onTransfer2 = vi.fn(); const onClose2 = vi.fn();
    render(<LeaveVoicemail callId="c1" target={{ ...base, answerRule: "transfer", transferToId: "c", transferToName: "Chi" }}
      onClose={onClose2} onTransfer={onTransfer2} />);
    expect(onTransfer2).toHaveBeenCalledWith("c");
    expect(onClose2).toHaveBeenCalled();
    cleanup();
    const { AnswerRulesCard } = await import("../modules/settings/AnswerRulesCard");
    const { QueryClient, QueryClientProvider } = await import("@tanstack/react-query");
    render(<QueryClientProvider client={new QueryClient()}><AnswerRulesCard settings={{ voicemailAnswerRule: "transfer" } as never} apply={vi.fn()} /></QueryClientProvider>);
    expect(screen.getByText("Where should they be transferred?")).toBeTruthy();
  });
});
