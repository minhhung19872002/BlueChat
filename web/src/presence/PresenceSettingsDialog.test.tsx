import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";
import type { MyPresence } from "../api/presence";

const presence = { me: vi.fn(), setStatus: vi.fn(), setOutOfOffice: vi.fn(), setPriority: vi.fn(), setWorkPlan: vi.fn(), setWorkHours: vi.fn() };
const people = vi.fn();
vi.mock("../api/presence", async (original) => ({ ...(await original<typeof import("../api/presence")>()), presenceApi: presence }));
vi.mock("../api/client", async (original) => ({ ...(await original<typeof import("../api/client")>()), api: { people: (q: string) => people(q) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { PresenceSettingsDialog, durationEnd } = await import("./PresenceSettingsDialog");

const mine = (change: Partial<MyPresence> = {}): MyPresence => ({
  presence: { userId: "me", availability: 0, message: null, showMessageWhenMessaging: false, outOfOffice: false, outOfOfficeMessage: null },
  setStatus: null, setStatusUntil: null, messageUntil: null, outOfOfficeStart: null, outOfOfficeEnd: null, priorityAccess: ["b"],
  priorityNames: { b: "Bob" }, ...change,
});

describe("status settings", () => {
  it("ends a status after the chosen time", () => {
    const now = new Date(2026, 11, 2, 10, 0, 0); // a Wednesday
    expect(new Date(durationEnd("30m", now)).getTime() - now.getTime()).toBe(30 * 60_000);
    const week = new Date(durationEnd("week", now));
    expect([week.getDay(), week.getHours()]).toEqual([0, 23]);
  });

  it("sets a status for a while, turns out of office on and manages priority access", async () => {
    presence.me.mockResolvedValue(mine());
    presence.setStatus.mockResolvedValue(mine({ setStatus: 1 }));
    presence.setOutOfOffice.mockResolvedValue(mine());
    presence.setPriority.mockResolvedValue(mine({ priorityAccess: ["b", "c"], priorityNames: { b: "Bob", c: "Cy" } }));
    people.mockResolvedValue([{ userId: "c", displayName: "Cy", email: null, isGuest: false }]);
    render(<PresenceSettingsDialog onClose={() => undefined} />);

    fireEvent.click(await screen.findByRole("button", { name: "Done" }));
    await waitFor(() => expect(presence.setStatus).toHaveBeenCalledWith(1, expect.any(String)));

    fireEvent.click(screen.getByRole("tab", { name: "Out of office" }));
    fireEvent.click(await screen.findByLabelText("Turn on out of office"));
    fireEvent.change(screen.getByLabelText("Message people see"), { target: { value: "Back Monday" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(presence.setOutOfOffice).toHaveBeenCalledWith(expect.any(String), null, "Back Monday"));

    fireEvent.click(screen.getByRole("tab", { name: "Priority access" }));
    expect(await screen.findByText(/Bob/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Add someone"), { target: { value: "Cy" } });
    fireEvent.click(await screen.findByRole("button", { name: "Add" }));
    await waitFor(() => expect(presence.setPriority).toHaveBeenCalledWith(["b", "c"]));
  });

  it("keeps a usual week of work locations, Monday shown first and Sunday first to the API (T-479)", async () => {
    presence.me.mockResolvedValue(mine({ workPlan: [null, 1, null, null, null, null, null], workPlanTimeZone: "Asia/Ho_Chi_Minh" }));
    presence.setWorkPlan.mockResolvedValue(mine());
    render(<PresenceSettingsDialog onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Usual week" }));
    const monday = await screen.findByRole("combobox", { name: "Monday" }) as HTMLSelectElement;
    expect(monday.value).toBe("1");
    expect(screen.getAllByRole("combobox")[0]).toBe(monday);
    expect(screen.getByText("Days follow the time zone Asia/Ho_Chi_Minh.")).toBeTruthy();
    fireEvent.change(screen.getByRole("combobox", { name: "Friday" }), { target: { value: "2" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(presence.setWorkPlan).toHaveBeenCalledWith([null, 1, null, null, null, 2, null], expect.any(String), true));
    // T-776: keep my work location to myself.
    fireEvent.change(screen.getByRole("combobox", { name: "Share your location with people in my organization" }), { target: { value: "hide" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(presence.setWorkPlan).toHaveBeenLastCalledWith([null, 1, null, null, null, 2, null], expect.any(String), false));
  });

  it("sets my work hours on the days I tick, Monday to Friday at first (T-482)", async () => {
    presence.me.mockResolvedValue(mine());
    presence.setWorkHours.mockResolvedValue(mine({ workStartMinute: 480, workEndMinute: 1020, workDays: 0b0111110 }));
    render(<PresenceSettingsDialog onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Usual week" }));
    fireEvent.click(await screen.findByLabelText("Set my work hours"));
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "08:00" } });
    // A start after the end is not saved.
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "07:00" } });
    expect(screen.getByRole("alert").textContent).toBe("Choose a start before the end and at least one day.");
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "17:00" } });
    fireEvent.click(screen.getByRole("button", { name: "Save work hours" }));
    await waitFor(() => expect(presence.setWorkHours).toHaveBeenCalledWith(480, 1020, 0b0111110, expect.any(String), null));
  });

  it("sets different hours each day (T-490)", async () => {
    presence.me.mockResolvedValue(mine());
    presence.setWorkHours.mockResolvedValue(mine());
    render(<PresenceSettingsDialog onClose={() => undefined} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Usual week" }));
    fireEvent.click(await screen.findByLabelText("Set my work hours"));
    fireEvent.click(screen.getByLabelText("Different hours each day"));
    fireEvent.change(screen.getByLabelText("Friday end"), { target: { value: "12:00" } });
    fireEvent.change(screen.getByLabelText("Monday start"), { target: { value: "10:00" } });
    fireEvent.change(screen.getByLabelText("Monday end"), { target: { value: "09:00" } });
    expect(screen.getByRole("alert")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Monday end"), { target: { value: "17:00" } });
    fireEvent.click(screen.getByRole("button", { name: "Save work hours" }));
    await waitFor(() => expect(presence.setWorkHours).toHaveBeenCalledWith(600, 1020, 0b0111110, expect.any(String),
      [540, 1020, 600, 1020, 540, 1020, 540, 1020, 540, 1020, 540, 720, 540, 1020]));
    // T-777: a second range on Friday afternoon.
    fireEvent.click(screen.getByRole("button", { name: "Add work hours on Friday" }));
    fireEvent.change(screen.getByLabelText("Friday second start"), { target: { value: "11:00" } });
    expect(screen.getByRole("alert")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Friday second start"), { target: { value: "13:00" } });
    fireEvent.change(screen.getByLabelText("Friday second end"), { target: { value: "15:00" } });
    fireEvent.click(screen.getByRole("button", { name: "Save work hours" }));
    await waitFor(() => expect(presence.setWorkHours).toHaveBeenLastCalledWith(600, 1020, 0b0111110, expect.any(String),
      [540, 1020, 600, 1020, 540, 1020, 540, 1020, 540, 1020, 540, 720, 540, 1020, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 780, 900, 0, 0]));
  });
});
