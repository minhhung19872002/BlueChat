import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
const start = vi.fn(() => Promise.resolve());
const joinCall = vi.fn((_call: unknown) => Promise.resolve());
vi.mock("../../media/CallProvider", () => ({ useCalls: () => ({ start, joinCall, inCall: false }) }));
const pickUp = vi.fn((code: string) => code === "123456" ? Promise.resolve({ id: "parked-1" }) : Promise.reject(new Error("no")));
const callOnBehalf = vi.fn((_d: string, userId: string, _v: boolean) => Promise.resolve({ id: `for-${userId}` }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
const delegatorCallSettings = vi.fn((_id: string) => Promise.resolve({ callHandling: "ring", callTarget: "person", callGroup: [], delegates: ["me"], delegatesWhoManage: ["me"] }));
const saveDelegatorCallSettings = vi.fn((_id: string, s: object) => Promise.resolve(s));
const saveSettings = vi.fn((s: object) => Promise.resolve(s));
vi.mock("../../api/client", () => ({ api: { saveSettings: (s: object) => saveSettings(s), delegatorCallSettings: (id: string) => delegatorCallSettings(id),
  saveDelegatorCallSettings: (id: string, s: object) => saveDelegatorCallSettings(id, s), person: (id: string) => Promise.resolve({ userId: id, displayName: id, managers: [], directReports: [] }),
  delegators: () => Promise.resolve([]), groupConversation: (title: string, ids: string[]) => groupConversation(title, ids) } }));
const groupConversation = vi.fn((_title: string, _ids: string[]) => Promise.resolve({ id: "group-1" }));
const heldForMe = vi.fn(() => Promise.resolve([] as unknown[]));
const delegateResume = vi.fn((id: string) => Promise.resolve({ id }));
const delegateJoin = vi.fn((id: string) => Promise.resolve({ id }));
const history = vi.fn();
const removeFromHistory = vi.fn((_id: string) => Promise.resolve());
const speedDial = vi.fn(() => Promise.resolve([] as { userId: string; displayName: string }[]));
const setSpeedDial = vi.fn((ids: string[]) => Promise.resolve(ids.map((id) => ({ userId: id, displayName: id === "b" ? "Binh" : "An" }))));
const people = vi.fn((_q: string) => Promise.resolve([{ userId: "a", displayName: "An", email: null }, { userId: "b", displayName: "Binh", email: null }]));
const direct = vi.fn((userId: string) => Promise.resolve({ id: `direct-${userId}` }));
const delegators = vi.fn(() => Promise.resolve([] as { userId: string; displayName: string; onCallWith?: { userId: string; displayName: string }[] | null }[]));
const contactGroups = vi.fn(() => Promise.resolve([] as { name: string; people: { userId: string; displayName: string }[] }[]));
const names: Record<string, string> = { a: "An", b: "Binh" };
const setContactGroups = vi.fn((groups: { name: string; userIds: string[] }[]) =>
  Promise.resolve(groups.map((g) => ({ name: g.name, people: g.userIds.map((id) => ({ userId: id, displayName: names[id] ?? id })) }))));
vi.mock("../../api/calls", async (original) => ({
  ...(await original<typeof import("../../api/calls")>()),
  callsApi: { history: () => history(), removeFromHistory: (id: string) => removeFromHistory(id), speedDial: () => speedDial(), setSpeedDial: (ids: string[]) => setSpeedDial(ids),
    people: (q: string) => people(q), direct: (id: string) => direct(id), contactGroups: () => contactGroups(), delegators: () => delegators(), delegateJoin: (id: string) => delegateJoin(id), delegateResume: (id: string) => delegateResume(id), heldForMe: () => heldForMe(), callOnBehalf: (d: string, u: string, v: boolean) => callOnBehalf(d, u, v), pickUp: (code: string) => pickUp(code),
    setContactGroups: (groups: { name: string; userIds: string[] }[]) => setContactGroups(groups) },
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: CallsPage, describe: describeCall } = await import("./CallsPage");

const entry = (over: object) => ({ callId: "c", conversationId: "chat", video: false, outgoing: false, myResponse: 1, state: 2,
  startedAt: "2026-11-30T08:00:00Z", durationSeconds: 65, others: [{ userId: "a", displayName: "Alice" }], ...over });

describe("calls page", () => {
  it("names each call from my side", () => {
    expect(describeCall(entry({ myResponse: 3 }))).toBe("calls.missed");
    expect(describeCall(entry({ myResponse: 2 }))).toBe("calls.declined");
    expect(describeCall(entry({ outgoing: true }))).toBe("calls.outgoing");
    expect(describeCall(entry({ outgoing: true, durationSeconds: null }))).toBe("calls.outgoingUnanswered");
    expect(describeCall(entry({}))).toBe("calls.incoming");
  });

  it("makes a call by name: one person in our chat, several in a new group chat (T-782)", async () => {
    history.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    const box = screen.getByLabelText("Type a name");
    expect((screen.getByRole("button", { name: "Audio call" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(box, { target: { value: "bi" } });
    fireEvent.click(await screen.findByRole("button", { name: "Binh" }));
    fireEvent.click(screen.getByRole("button", { name: "Video call" }));
    await waitFor(() => expect(start).toHaveBeenCalledWith("direct-b", true));
    fireEvent.change(box, { target: { value: "an" } });
    fireEvent.click(await screen.findByRole("button", { name: "An" }));
    fireEvent.change(box, { target: { value: "bi" } });
    fireEvent.click(await screen.findByRole("button", { name: "Binh" }));
    fireEvent.click(screen.getByRole("button", { name: "Audio call" }));
    await waitFor(() => expect(start).toHaveBeenLastCalledWith("group-1", false));
    expect(groupConversation).toHaveBeenCalledWith("An, Binh", ["a", "b"]);
  });

  it("changes the microphone and call forwarding on the page (T-1031)", async () => {
    history.mockResolvedValue([]);
    localStorage.removeItem("bc.devices");
    Object.defineProperty(navigator, "mediaDevices", { configurable: true, value: {
      enumerateDevices: () => Promise.resolve([{ kind: "audioinput", deviceId: "usb", label: "Desk mic" }]) } });
    const { useSession } = await import("../../store/session");
    useSession.getState().setSettings({ ...useSession.getState().settings, callHandling: "ring", callGroup: ["a"], delegates: [] });
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByRole("option", { name: "Desk mic" });
    fireEvent.change(screen.getByLabelText("Microphone"), { target: { value: "usb" } });
    expect(JSON.parse(localStorage.getItem("bc.devices")!).microphone).toBe("usb");
    // Only what is set up is offered: a call group, no delegates and no contact.
    const forwarding = screen.getByLabelText<HTMLSelectElement>("Call forwarding");
    expect([...forwarding.options].map((o) => o.textContent)).toEqual(["Don't forward", "Forward to: Voicemail", "Forward to: My call group"]);
    fireEvent.change(forwarding, { target: { value: "callGroup" } });
    await waitFor(() => expect(saveSettings).toHaveBeenCalledWith(expect.objectContaining({ callHandling: "forward", callTarget: "callGroup" })));
    // Refused: it goes back, and says so.
    await waitFor(() => expect(forwarding.disabled).toBe(false));
    saveSettings.mockRejectedValueOnce(new Error("no"));
    fireEvent.change(forwarding, { target: { value: "none" } });
    expect((await screen.findByRole("alert")).textContent).toContain("wasn't saved");
    expect(forwarding.value).toBe("callGroup");
    expect(screen.getByRole("link", { name: "More settings" }).getAttribute("href")).toBe("/settings#calls");
    localStorage.removeItem("bc.devices");
  });

  it("shows the last calls first and the rest on request (T-952)", async () => {
    history.mockResolvedValue(Array.from({ length: 18 }, (_, i) => entry({ callId: String(i) })));
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Show 3 more calls" }));
    expect(document.querySelectorAll(".bc-calls-list > li")).toHaveLength(18);
    expect(screen.queryByRole("button", { name: /more calls/ })).toBeNull();
  });

  it("filters the history to missed calls and adds someone to speed dial from it (T-783)", async () => {
    history.mockResolvedValue([entry({ callId: "1", myResponse: 3, durationSeconds: null }),
      entry({ callId: "2", outgoing: true, conversationId: "chat2", others: [{ userId: "b", displayName: "Binh" }] })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("Outgoing · 1:05")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Missed" }));
    expect(screen.queryByText("Outgoing · 1:05")).toBeNull();
    expect(screen.getByText("Missed call")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "All calls" }));
    fireEvent.click(await screen.findByRole("button", { name: "Add Binh to speed dial" }));
    await waitFor(() => expect(setSpeedDial).toHaveBeenCalledWith(["b"]));
  });

  it("adds someone from the history to a contact group they are not in (T-934)", async () => {
    history.mockResolvedValue([entry({ callId: "2", conversationId: "chat2", others: [{ userId: "b", displayName: "Binh" }] })]);
    const groups = [{ name: "Project", people: [{ userId: "a", displayName: "An" }] }, { name: "Family", people: [{ userId: "b", displayName: "Binh" }] }];
    contactGroups.mockResolvedValue(groups);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Add Binh to a contact group" }));
    expect(await screen.findByRole("menuitem", { name: "Project" })).toBeTruthy();
    expect(screen.queryByRole("menuitem", { name: "Family" })).toBeNull();
    fireEvent.click(screen.getByRole("menuitem", { name: "Project" }));
    await waitFor(() => expect(setContactGroups).toHaveBeenLastCalledWith([{ name: "Project", userIds: ["a", "b"] }, { name: "Family", userIds: ["b"] }]));
    contactGroups.mockResolvedValue([]);
  });

  it("removes a call from my history (T-788)", async () => {
    history.mockResolvedValueOnce([entry({ callId: "1" })]).mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Remove from view" }));
    await waitFor(() => expect(removeFromHistory).toHaveBeenCalledWith("1"));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Remove from view" })).toBeNull());
  });

  it("lists the history and calls back", async () => {
    history.mockResolvedValue([entry({ callId: "1", myResponse: 3, durationSeconds: null }), entry({ callId: "2", outgoing: true, conversationId: "chat2" })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("Missed call")).toBeTruthy();
    expect(screen.getByText("Outgoing · 1:05")).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: "Video call Alice" })[1]!);
    expect(start).toHaveBeenCalledWith("chat2", true);
  });

  it("says whom a call was taken for, or who took mine, and offers no call back into someone else's chat (T-531)", async () => {
    history.mockResolvedValue([entry({ callId: "1", onBehalfOf: { userId: "b", displayName: "Bob" } }),
      entry({ callId: "2", answeredBy: { userId: "c", displayName: "Cara" } })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("For Bob")).toBeTruthy();
    expect(screen.getByText("Answered by Cara")).toBeTruthy();
    expect(screen.getAllByRole("button", { name: "Video call Alice" })).toHaveLength(1);
  });

  it("shows the shared line's calls on their own (T-544)", async () => {
    history.mockResolvedValue([entry({ callId: "1", onBehalfOf: { userId: "b", displayName: "Bob" } }), entry({ callId: "2" }),
      entry({ callId: "3", answeredBy: { userId: "c", displayName: "Cara" } })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByText("For Bob");
    expect(screen.getAllByRole("listitem").filter((li) => li.closest(".bc-calls-list"))).toHaveLength(3);
    fireEvent.click(screen.getByRole("button", { name: "Shared line calls" }));
    expect(screen.getAllByRole("listitem").filter((li) => li.closest(".bc-calls-list"))).toHaveLength(2);
    fireEvent.click(screen.getByRole("button", { name: "All calls" }));
    expect(screen.getAllByRole("listitem").filter((li) => li.closest(".bc-calls-list"))).toHaveLength(3);
  });

  it("offers no shared line filter without such calls (T-544)", async () => {
    history.mockResolvedValue([entry({ callId: "2" })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    await screen.findByRole("button", { name: "Video call Alice" });
    expect(screen.queryByRole("button", { name: "Shared line calls" })).toBeNull();
  });

  it("lists the people I take calls for and whom they are on a call with (T-532)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: [{ userId: "a", displayName: "Alice" }] },
      { userId: "e", displayName: "Eve", onCallWith: null }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("People you take calls for")).toBeTruthy();
    expect(screen.getByText("On a call with Alice")).toBeTruthy();
    expect(screen.getByText("Not on a call")).toBeTruthy();
  });

  it("picks up a parked call with its code, and says when no call has it (T-535)", async () => {
    history.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    const input = await screen.findByLabelText("Code of the parked call");
    fireEvent.change(input, { target: { value: "12a3" } });
    expect((input as HTMLInputElement).value).toBe("123");
    fireEvent.change(input, { target: { value: "999999" } });
    fireEvent.click(screen.getByRole("button", { name: "Pick up" }));
    expect(await screen.findByText("No parked call has that code.")).toBeTruthy();
    fireEvent.change(input, { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "Pick up" }));
    await waitFor(() => expect(joinCall).toHaveBeenCalledWith({ id: "parked-1" }));
  });

  it("calls someone on a delegator's behalf, found by name (T-539)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: null }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.change(await screen.findByLabelText("Call someone for Bob"), { target: { value: "an" } });
    fireEvent.click(await screen.findByRole("button", { name: "Call An for Bob" }, { timeout: 2000 }));
    await waitFor(() => expect(callOnBehalf).toHaveBeenCalledWith("b", "a", false));
    await waitFor(() => expect(joinCall).toHaveBeenCalledWith({ id: "for-a" }));
  });

  it("opens the call settings of a delegator who lets me manage them, and saves a change for them (T-540)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: null, canManage: true } as never]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Bob's call settings" }));
    await waitFor(() => expect(delegatorCallSettings).toHaveBeenCalledWith("b"));
    fireEvent.click(await screen.findByRole("switch", { name: "Announce when delegates join the call" }));
    await waitFor(() => expect(saveDelegatorCallSettings).toHaveBeenCalledWith("b", expect.objectContaining({ announceDelegateJoins: true, delegates: ["me"] })));
  });

  it("resumes a call a delegate holds for me (T-546)", async () => {
    history.mockResolvedValue([]);
    heldForMe.mockResolvedValue([{ callId: "c9", delegateId: "c", delegateName: "Cara", others: [{ userId: "d", displayName: "Dan" }] }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("Cara is holding your call with Dan")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Resume" }));
    await waitFor(() => expect(delegateResume).toHaveBeenCalledWith("c9"));
    await waitFor(() => expect(joinCall).toHaveBeenCalledWith({ id: "c9" }));
  });

  it("resumes a delegator's held call, taking it over (T-541)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: [], callId: "c1", onHold: true } as never]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Resume for Bob" }));
    await waitFor(() => expect(delegateResume).toHaveBeenCalledWith("c1"));
    await waitFor(() => expect(joinCall).toHaveBeenCalledWith({ id: "c1" }));
  });

  it("offers no resume when the delegator took Pick up held calls away (T-545)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: [], callId: "c1", onHold: true, canPickUpHeld: false } as never]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("button", { name: "Join for Bob" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Resume for Bob" })).toBeNull();
  });

  it("joins a delegator's call, unless they locked it (T-533)", async () => {
    history.mockResolvedValue([]);
    delegators.mockResolvedValue([{ userId: "b", displayName: "Bob", onCallWith: [], callId: "k1", callLocked: false } as never,
      { userId: "e", displayName: "Eve", onCallWith: [], callId: "k2", callLocked: true } as never]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Join for Bob" }));
    await waitFor(() => expect(joinCall).toHaveBeenCalledWith({ id: "k1" }));
    expect(screen.getByText("Locked")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Join for Eve" })).toBeNull();
  });

  it("opens a person's profile card from their name in the history (T-344)", async () => {
    history.mockResolvedValue([entry({ callId: "1" })]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.click(await screen.findByRole("button", { name: "Show Alice's profile" }));
    expect(await screen.findByRole("dialog", { name: "Profile of Alice" })).toBeTruthy();
  });

  it("adds people to speed dial, calls them in their one-on-one chat and removes them", async () => {
    history.mockResolvedValue([]);
    speedDial.mockResolvedValue([{ userId: "a", displayName: "An" }]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByText("An")).toBeTruthy();

    fireEvent.change(screen.getByRole("textbox", { name: "Add someone to speed dial" }), { target: { value: "bi" } });
    fireEvent.click(await screen.findByRole("button", { name: "Binh" }));
    await waitFor(() => expect(setSpeedDial).toHaveBeenCalledWith(["a", "b"]));
    expect(await screen.findByRole("button", { name: "Video call Binh" })).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Video call Binh" }));
    await waitFor(() => expect(start).toHaveBeenCalledWith("direct-b", true));
    expect(direct).toHaveBeenCalledWith("b");

    fireEvent.click(screen.getByRole("button", { name: "Remove An from speed dial" }));
    await waitFor(() => expect(setSpeedDial).toHaveBeenLastCalledWith(["b"]));
  });

  it("shows the empty state without calls", async () => {
    history.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    expect(await screen.findAllByText("No calls yet")).not.toHaveLength(0);
  });

  it("creates a contact group, adds a contact, calls them, renames and deletes the group (T-489)", async () => {
    history.mockResolvedValue([]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><CallsPage /></MemoryRouter></QueryClientProvider>);
    fireEvent.change(await screen.findByLabelText("New contact group name"), { target: { value: " Project " } });
    fireEvent.click(screen.getByRole("button", { name: "Create" }));
    await waitFor(() => expect(setContactGroups).toHaveBeenLastCalledWith([{ name: "Project", userIds: [] }]));

    fireEvent.change(await screen.findByLabelText("Add a contact to Project"), { target: { value: "Bi" } });
    fireEvent.click(await screen.findByRole("button", { name: "Binh" }));
    await waitFor(() => expect(setContactGroups).toHaveBeenLastCalledWith([{ name: "Project", userIds: ["b"] }]));
    fireEvent.click(await screen.findByRole("button", { name: "Call Binh" }));
    await waitFor(() => expect(start).toHaveBeenCalledWith("direct-b", false));

    // A second group cannot take the same name.
    fireEvent.change(screen.getByLabelText("New contact group name"), { target: { value: "project" } });
    expect(screen.getByRole("alert").textContent).toBe("There is already a group with this name.");

    fireEvent.click(screen.getByRole("button", { name: "Rename" }));
    fireEvent.change(screen.getByLabelText("Group name"), { target: { value: "Launch" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(setContactGroups).toHaveBeenLastCalledWith([{ name: "Launch", userIds: ["b"] }]));

    vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(await screen.findByRole("button", { name: "Delete group" }));
    await waitFor(() => expect(setContactGroups).toHaveBeenLastCalledWith([]));
  });
});
