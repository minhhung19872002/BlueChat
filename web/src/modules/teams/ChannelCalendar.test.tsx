import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const channel = vi.fn();
const addToCalendar = vi.fn((id: string) => Promise.resolve({ id }));
vi.mock("../../api/meetings", () => ({ meetingsApi: { channel: (...args: unknown[]) => channel(...args), addToCalendar: (id: string) => addToCalendar(id) } }));
vi.mock("../../store/session", () => ({ useSession: (pick: (s: { me: { userId: string } }) => unknown) => pick({ me: { userId: "me" } }) }));
vi.mock("../calendar/NewMeetingDialog", () => ({
  NewMeetingDialog: (props: { initialChannel: string; day: Date }) => <p data-day={props.day.toISOString()}>new meeting in {props.initialChannel}</p>,
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ChannelCalendar } = await import("./ChannelCalendar");

const at = (days: number, hours: number) => { const d = new Date(); d.setHours(0, 0, 0, 0); return new Date(d.getTime() + days * 86_400_000 + hours * 3_600_000); };
const meeting = (id: string, title: string, start: Date, cancelled = false) => ({ id, title, startAt: start.toISOString(),
  endAt: new Date(start.getTime() + 3_600_000).toISOString(), conversationId: `post-${id}`, cancelled, organizerId: "ann", myResponse: null as number | null });
const show = (onJoin = vi.fn(), canSchedule = true) => render(<QueryClientProvider client={new QueryClient()}>
  <ChannelCalendar teamId="t1" channelId="c1" timeZone="UTC" onJoin={onJoin} canSchedule={canSchedule} /></QueryClientProvider>);

describe("channel calendar (T-547)", () => {
  it("shows the channel's meetings of the week by day, joins one from its post, and pages a week on", async () => {
    channel.mockResolvedValueOnce([meeting("m1", "Planning", at(1, 10)), meeting("m2", "Retro", at(2, 15), true)]).mockResolvedValue([]);
    const onJoin = vi.fn();
    show(onJoin);
    expect(await screen.findByText("Planning")).toBeTruthy();
    expect(screen.getByText("Cancelled")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Join Retro" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Join Planning" }));
    expect(onJoin).toHaveBeenCalledWith("post-m1");
    const [teamId, channelId, from, to] = channel.mock.calls[0] as [string, string, Date, Date];
    expect([teamId, channelId]).toEqual(["t1", "c1"]);
    expect(to.getTime() - from.getTime()).toBe(7 * 86_400_000);
    fireEvent.click(screen.getByRole("button", { name: "Next week" }));
    expect(await screen.findByText("No meetings in this channel this week.")).toBeTruthy();
    expect((channel.mock.calls[1]![2] as Date).getTime()).toBe(to.getTime());
  });

  it("adds a new event in this channel, unless scheduling is not open here", async () => {
    channel.mockResolvedValue([]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Add new event" }));
    expect(screen.getByText("new meeting in t1/c1")).toBeTruthy();
    cleanup();
    show(vi.fn(), false);
    await waitFor(() => expect(channel).toHaveBeenCalled());
    expect(screen.queryByRole("button", { name: "Add new event" })).toBeNull();
  });

  it("a new event starts from today's date east of Greenwich too, not from yesterday's (BUG-324)", async () => {
    vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-26T03:00:00Z") });
    try {
      channel.mockResolvedValue([]);
      render(<QueryClientProvider client={new QueryClient()}><ChannelCalendar teamId="t1" channelId="c1" timeZone="Asia/Ho_Chi_Minh" /></QueryClientProvider>);
      expect((channel.mock.calls[0]![2] as Date).toISOString()).toBe("2026-12-25T17:00:00.000Z"); // the week starts at midnight there
      fireEvent.click(await screen.findByRole("button", { name: "Add new event" }));
      expect(screen.getByText("new meeting in t1/c1").dataset.day).toBe("2026-12-26T00:00:00.000Z");
    } finally { vi.useRealTimers(); }
  });

  it("puts a channel meeting in my own calendar, unless it is already there or mine (T-548)", async () => {
    channel.mockResolvedValue([meeting("m1", "Planning", at(1, 10)), { ...meeting("m3", "Invited", at(1, 12)), myResponse: 0 },
      { ...meeting("m4", "Mine", at(1, 14)), organizerId: "me" }]);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Add Planning to my calendar" }));
    await waitFor(() => expect(addToCalendar).toHaveBeenCalledWith("m1"));
    expect(await screen.findByText("In your calendar")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add Invited to my calendar" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Add Mine to my calendar" })).toBeNull();
  });
});
