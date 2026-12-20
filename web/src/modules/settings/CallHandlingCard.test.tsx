import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import type { UserSettings } from "../../api/types";

const person = vi.fn((id: string) => Promise.resolve({ userId: id, displayName: id === "u1" ? "Cara" : "Dan" }));
const delegators = vi.fn(() => Promise.resolve([] as { userId: string; displayName: string }[]));
const memberships = vi.fn(() => Promise.resolve([{ userId: "o1", displayName: "Olga" }]));
vi.mock("../../api/client", () => ({ api: { person: (id: string) => person(id), delegators: () => delegators(), callGroupMemberships: () => memberships() } }));
const people = vi.fn((_q: string) => Promise.resolve([{ userId: "u1", displayName: "Cara" }, { userId: "u2", displayName: "Dan" }]));
vi.mock("../../api/calls", () => ({ callsApi: { people: (q: string) => people(q) } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined,
  addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { CallHandlingCard } = await import("./CallHandlingCard");
const { useSession } = await import("../../store/session");

const show = (settings: Partial<UserSettings>, apply = vi.fn()) => {
  render(<QueryClientProvider client={new QueryClient()}><CallHandlingCard settings={settings as UserSettings} apply={apply} /></QueryClientProvider>);
  return apply;
};

describe("call handling (T-528)", () => {
  it("rings only me by default and turns call group calls on", () => {
    const apply = show({});
    expect(screen.queryByText("Contact")).toBeNull();
    fireEvent.click(screen.getByRole("switch", { name: "Ring me for call groups I'm in" }));
    expect(apply).toHaveBeenCalledWith({ callGroupCalls: true });
  });

  it("forwards to a contact found by name, and fills the call group", async () => {
    const apply = show({ callHandling: "forward", callTarget: "person", callGroup: ["u1"] });
    expect(await screen.findByText("Cara")).toBeTruthy();
    expect(screen.getByText("My call group (1 of 25)")).toBeTruthy();
    const [contact, group] = screen.getAllByLabelText("Find a person");
    fireEvent.change(contact!, { target: { value: "da" } });
    fireEvent.click(await screen.findByRole("button", { name: "Add Dan" }, { timeout: 2000 }));
    expect(apply).toHaveBeenCalledWith({ callTargetUserId: "u2" });
    fireEvent.change(group!, { target: { value: "da" } });
    const adds = await screen.findAllByRole("button", { name: "Add Dan" }, { timeout: 2000 });
    fireEvent.click(adds[adds.length - 1]!);
    expect(apply).toHaveBeenLastCalledWith({ callGroup: ["u1", "u2"] });
  });
  it("delays ringing the others with simultaneous ring, no delay by default (T-764)", () => {
    show({ callHandling: "alsoRing", callTarget: "person" });
    expect(screen.getByTitle("No delay")).toBeTruthy();
    cleanup();
    show({ callHandling: "forward", callTarget: "person" });
    expect(screen.queryByLabelText("Delay before ringing the others")).toBeNull();
  });

  it("rings the call group in the order chosen, moving members up and down (T-765)", async () => {
    const apply = show({ callHandling: "forward", callTarget: "callGroup", callGroup: ["u1", "u2"], callGroupOrder: "inOrder" });
    expect(screen.getByTitle("In the order below")).toBeTruthy();
    fireEvent.click(await screen.findByRole("button", { name: "Move Dan up" }));
    expect(apply).toHaveBeenCalledWith({ callGroup: ["u2", "u1"] });
    expect(screen.queryByRole("button", { name: "Move Cara up" })).toBeNull();
  });

  it("sends unanswered calls to a contact instead of voicemail (T-766)", async () => {
    const apply = show({ unansweredTarget: "person", unansweredTargetUserId: "u1" });
    expect(screen.getByTitle("A contact")).toBeTruthy();
    expect(await screen.findByText("Cara")).toBeTruthy();
    cleanup();
    show({ callHandling: "forward", callTarget: "person" }, apply);
    expect(screen.queryByLabelText("If unanswered")).toBeNull();
  });

  it("sets how each call group I am in notifies me, and rings in order only up to 5 members (T-767)", async () => {
    const apply = show({ callGroupCalls: true, callGroupNotifications: { o1: "banner" } });
    expect(await screen.findByText("In 1 call group")).toBeTruthy();
    expect(screen.getByTitle("Banner only")).toBeTruthy();
    fireEvent.mouseDown(screen.getByLabelText("Olga"));
    fireEvent.click(await screen.findByText("Mute"));
    expect(apply).toHaveBeenCalledWith({ callGroupNotifications: { o1: "mute" } });
    cleanup();
    show({ callHandling: "forward", callTarget: "callGroup", callGroup: ["u1", "u2", "u3", "u4", "u5", "u6"] });
    fireEvent.mouseDown(screen.getByLabelText("Ring order"));
    expect((await screen.findByText("In the order below")).closest(".ant-select-item")?.className).toContain("disabled");
  });

  it("forwards every call to voicemail, unless the calling policy turns voicemail off (T-763)", () => {
    const before = useSession.getState().me;
    try {
      useSession.setState({ me: { ...(before ?? {}), voicemailAllowed: true } as NonNullable<typeof before> });
      show({ callHandling: "forward", callTarget: "voicemail" });
      expect(screen.getByTitle("Voicemail")).toBeTruthy();
      cleanup();
      useSession.setState({ me: { ...(before ?? {}), voicemailAllowed: false, callForwarding: false, callGroups: false, delegation: false } as NonNullable<typeof before> });
      show({});
      fireEvent.mouseDown(screen.getByLabelText("When someone calls me one-on-one"));
      expect(screen.queryByText("Forward my calls")).toBeNull();
    } finally {
      useSession.setState({ me: before });
    }
  });

  it("keeps delegates, who forwarding can ring (T-529)", async () => {
    const apply = show({ callHandling: "alsoRing", callTarget: "delegates", delegates: ["u1"] });
    expect(await screen.findByText("Manage delegates (1 of 25)")).toBeTruthy();
    expect(screen.queryByText("Contact")).toBeNull();
    const finders = screen.getAllByLabelText("Find a person");
    fireEvent.change(finders[1]!, { target: { value: "da" } });
    fireEvent.click(await screen.findByRole("button", { name: "Add Dan" }, { timeout: 2000 }));
    expect(apply).toHaveBeenCalledWith({ delegates: ["u1", "u2"], delegatesWhoManage: [], delegatesWithoutHeldPickUp: [] });
    // A tone when they join (T-534), offered once there are delegates.
    fireEvent.click(screen.getByRole("switch", { name: "Announce when delegates join the call" }));
    expect(apply).toHaveBeenCalledWith({ announceDelegateJoins: true });
  });
  it("says whose calls I take as their delegate (T-530)", async () => {
    delegators.mockResolvedValueOnce([{ userId: "b", displayName: "Bob" }, { userId: "e", displayName: "Eve" }]);
    show({});
    expect(await screen.findByText("You take calls for: Bob, Eve")).toBeTruthy();
  });

  it("lets a delegate change my call settings, and drops that with the delegate (T-540)", async () => {
    const apply = show({ delegates: ["u1", "u2"], delegatesWhoManage: ["u2"] });
    fireEvent.click(await screen.findByLabelText("Cara can change my call and delegate settings"));
    expect(apply).toHaveBeenCalledWith({ delegatesWhoManage: ["u2", "u1"] });
    fireEvent.click(screen.getByRole("button", { name: "Remove Dan" }));
    expect(apply).toHaveBeenCalledWith({ delegates: ["u1"], delegatesWhoManage: [], delegatesWithoutHeldPickUp: [] });
  });

  it("shows only someone else's call settings when a delegate manages them (T-540)", () => {
    render(<QueryClientProvider client={new QueryClient()}><CallHandlingCard settings={{} as UserSettings} apply={vi.fn()} own={false} /></QueryClientProvider>);
    expect(screen.queryByRole("switch", { name: "Ring me for call groups I'm in" })).toBeNull();
    expect(delegators).not.toHaveBeenCalled();
  });

  it("takes Pick up held calls away from a delegate and gives it back (T-545)", async () => {
    const apply = show({ delegates: ["u1", "u2"], delegatesWithoutHeldPickUp: ["u2"] });
    const cara = await screen.findByLabelText("Cara can pick up my held calls");
    expect((cara as HTMLInputElement).checked).toBe(true);
    fireEvent.click(cara);
    expect(apply).toHaveBeenCalledWith({ delegatesWithoutHeldPickUp: ["u2", "u1"] });
    fireEvent.click(await screen.findByLabelText("Dan can pick up my held calls"));
    expect(apply).toHaveBeenCalledWith({ delegatesWithoutHeldPickUp: [] });
  });
});

describe("call handling as the calling policy allows (T-636)", () => {
  it("offers only what the policy allows, and only ringing me when it allows nothing", () => {
    const before = useSession.getState().me;
    useSession.setState({ me: { ...(before ?? {}), callForwarding: false, callGroups: false } as NonNullable<typeof before> });
    show({ callHandling: "forward", callTarget: "delegates" });
    expect(screen.queryByText(/My call group/)).toBeNull();
    expect(screen.queryByText("Contact")).toBeNull();
    expect(screen.getByText(/Manage delegates/)).toBeTruthy();
    cleanup();
    useSession.setState({ me: { ...(before ?? {}), callForwarding: false, callGroups: false, delegation: false } as NonNullable<typeof before> });
    show({});
    expect(screen.queryByText(/Manage delegates/)).toBeNull();
    useSession.setState({ me: before });
  });
});
