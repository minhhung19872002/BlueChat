import { act, cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { clearNotifications } from "../test/clearNotifications";
import "../i18n";

type Listener = () => void;
const state = vi.hoisted(() => ({ known: new Map<string, { availability: number }>(), listeners: new Set<() => void>(), watched: [] as string[][] }));
vi.mock("../presence/presenceStore", () => ({
  knownPresence: (id: string) => state.known.get(id) ?? null,
  onPresence: (listener: Listener) => { state.listeners.add(listener); return () => state.listeners.delete(listener); },
  watchPresence: (ids: string[]) => { state.watched.push(ids); return () => undefined; },
}));
vi.mock("../store/session", () => {
  const state = () => ({ settings: { notificationSound: false } });
  return { useSession: Object.assign((pick: (s: ReturnType<typeof state>) => unknown) => pick(state()), { getState: state }) };
});
const { notifyHost } = vi.hoisted(() => ({ notifyHost: vi.fn() }));
vi.mock("../desktop/bridge", () => ({ inDesktopApp: () => false, notifyHost }));

const { AvailabilityAlerts, alertPeople, setAvailabilityAlert, syncAvailabilityAlerts } = await import("./AvailabilityAlerts");

afterEach(async () => { cleanup(); await clearNotifications(); localStorage.removeItem("bc.presence.alerts"); state.known.clear(); state.listeners.clear(); notifyHost.mockClear(); });

const change = (id: string, availability: number) => act(() => { state.known.set(id, { availability }); state.listeners.forEach((listener) => listener()); });

describe("notify me when available (T-360)", () => {
  it("tells once when a chosen person turns Available, not for the first status seen or other changes", async () => {
    state.known.set("lan", { availability: 1 });
    setAvailabilityAlert({ userId: "lan", name: "Lan" }, true);
    render(<AvailabilityAlerts />);
    expect(state.watched.at(-1)).toEqual(["lan"]);
    change("lan", 4);
    expect(notifyHost).not.toHaveBeenCalled();
    change("lan", 0);
    expect(await screen.findByText("Lan is now available")).toBeTruthy();
    expect(notifyHost).toHaveBeenCalledTimes(1);
    change("lan", 0);
    expect(notifyHost).toHaveBeenCalledTimes(1);
  });

  it("keeps the chosen people on this device and forgets one turned off", () => {
    setAvailabilityAlert({ userId: "a", name: "A" }, true);
    setAvailabilityAlert({ userId: "b", name: "B" }, true);
    setAvailabilityAlert({ userId: "a", name: "A" }, false);
    expect(alertPeople()).toEqual([{ userId: "b", name: "B" }]);
  });

  it("takes the people my settings hold, from every device (T-578)", () => {
    setAvailabilityAlert({ userId: "lan", name: "Lan" }, true);
    syncAvailabilityAlerts([{ userId: "minh", name: "Minh" }]);
    expect(alertPeople()).toEqual([{ userId: "minh", name: "Minh" }]);
    syncAvailabilityAlerts(undefined);
    expect(alertPeople()).toEqual([{ userId: "minh", name: "Minh" }]);
  });
});
