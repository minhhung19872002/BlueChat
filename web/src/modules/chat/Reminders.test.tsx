import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { MessageReminder } from "../../api/types";

const api = vi.hoisted(() => ({
  reminders: vi.fn(),
  setReminder: vi.fn(),
  completeReminder: vi.fn(),
  removeReminder: vi.fn(),
}));
const navigate = vi.hoisted(() => vi.fn());
vi.mock("../../api/client", () => ({ api }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("react-router-dom", async (original) => ({ ...(await original<typeof import("react-router-dom")>()), useNavigate: () => navigate }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

import { RemindersPanel, reminderTarget } from "./Reminders";
import { RemindMe, reminderPresets } from "./RemindMe";

function wrap(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><MemoryRouter>{node}</MemoryRouter></QueryClientProvider>);
}

function reminder(id: string, status: number, text: string, extra: Partial<MessageReminder> = {}): MessageReminder {
  return {
    id, messageId: `m-${id}`, conversationId: "c1", dueAt: "2026-12-14T02:00:00Z", status, completedAt: status === 2 ? "2026-12-13T05:00:00Z" : null,
    message: { id: `m-${id}`, conversationId: "c1", sequence: 7, senderId: "u-ann", bodyText: text } as MessageReminder["message"], ...extra,
  };
}

describe("message reminders (T-046)", () => {
  it("offers later today only while two hours on is still today; tomorrow and next week fall at nine", () => {
    const morning = new Date(2026, 11, 14, 10, 0); // a Monday
    const keys = reminderPresets(morning).map((p) => p.key);
    expect(keys).toEqual(["now", "laterToday", "tomorrow", "nextWeek"]);
    const byKey = Object.fromEntries(reminderPresets(morning).map((p) => [p.key, p.at]));
    expect(byKey.laterToday!.getHours()).toBe(12);
    expect([byKey.tomorrow!.getDate(), byKey.tomorrow!.getHours()]).toEqual([15, 9]);
    expect([byKey.nextWeek!.getDate(), byKey.nextWeek!.getDay(), byKey.nextWeek!.getHours()]).toEqual([21, 1, 9]);
    expect(reminderPresets(new Date(2026, 11, 16, 23, 0)).map((p) => p.key)).not.toContain("laterToday");
  });

  it("sets a reminder from a message with a preset or a chosen time", async () => {
    api.setReminder.mockResolvedValue(reminder("r", 1, "x"));
    wrap(<RemindMe onSet={(at) => api.setReminder("m1", at.toISOString())} />);
    fireEvent.click(screen.getByRole("button", { name: "reminders.remindMe" }));
    fireEvent.click(within(screen.getByRole("group", { name: "reminders.remindMe" })).getByRole("button", { name: "reminders.preset.tomorrow" }));
    await waitFor(() => expect(screen.getByRole("status").textContent).toBe("reminders.setFor"));
    expect(api.setReminder.mock.calls[0]![0]).toBe("m1");
    expect(new Date(api.setReminder.mock.calls[0]![1] as string).getHours()).toBe(9);

    fireEvent.click(screen.getByRole("button", { name: "reminders.remindMe" }));
    fireEvent.click(screen.getByRole("button", { name: "reminders.preset.custom" }));
    fireEvent.change(screen.getByLabelText("reminders.customLabel"), { target: { value: "2027-01-05T14:30" } });
    fireEvent.click(screen.getByRole("button", { name: "reminders.setCustom" }));
    await waitFor(() => expect(api.setReminder).toHaveBeenCalledTimes(2));
    expect(api.setReminder.mock.calls[1]![1]).toBe(new Date(2027, 0, 5, 14, 30).toISOString());
  });

  it("lists reminders by status and completes, removes and opens them", async () => {
    api.reminders.mockResolvedValue([
      reminder("a", 0, "due one"), reminder("b", 1, "later one", { teamId: "t1", channelId: "ch1", conversationId: "p1" }), reminder("c", 2, "done one"),
    ]);
    api.completeReminder.mockResolvedValue(reminder("a", 2, "due one"));
    api.removeReminder.mockResolvedValue({ removed: true });
    wrap(<RemindersPanel nameOf={(id) => (id === "u-ann" ? "Ann" : id)} />);
    const due = await screen.findByRole("group", { name: "reminders.group.due" });
    expect(within(due).getByText("Ann: due one")).toBeTruthy();
    expect(within(screen.getByRole("group", { name: "reminders.group.upcoming" })).getByText("Ann: later one")).toBeTruthy();
    const completed = screen.getByRole("group", { name: "reminders.group.completed" });
    expect(within(completed).getByRole("button", { name: "reminders.reopen" })).toBeTruthy();

    fireEvent.click(within(due).getByRole("button", { name: "reminders.complete" }));
    await waitFor(() => expect(api.completeReminder).toHaveBeenCalledWith("m-a", true));
    fireEvent.click(within(completed).getByRole("button", { name: "reminders.remove" }));
    await waitFor(() => expect(api.removeReminder).toHaveBeenCalledWith("m-c"));
    fireEvent.click(within(screen.getByRole("group", { name: "reminders.group.upcoming" })).getByText("Ann: later one"));
    expect(navigate).toHaveBeenCalledWith("/teams?team=t1&channel=ch1&post=p1");
    expect(reminderTarget(reminder("a", 0, "x"))).toBe("/chat?c=c1&s=7&m=m-a");
  });

  it("says so when there are no reminders", async () => {
    api.reminders.mockResolvedValue([]);
    wrap(<RemindersPanel />);
    expect(await screen.findByText("reminders.empty")).toBeTruthy();
  });
});
