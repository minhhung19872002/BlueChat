import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const meetings = { list: vi.fn(), respond: vi.fn(), join: vi.fn() };
const channels = { ticket: vi.fn() };
const enter = vi.fn();
vi.mock("../../api/externalMeetings", () => ({ externalMeetingsApi: meetings }));
vi.mock("../../api/externalChannels", () => ({ externalChannelsApi: channels }));
vi.mock("../teams/ExternalMeeting", () => ({
  enterExternalMeeting: enter,
  ExternalMeeting: ({ ticket, suspectedOrganizer, chatHost }: { ticket: { callId: string }; suspectedOrganizer?: string | null; chatHost?: string | null }) =>
    <p>{`in room ${ticket.callId}${suspectedOrganizer ? `, warned about ${suspectedOrganizer}` : ""}`}<i>{`chat of ${chatHost}`}</i></p>,
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ExternalMeetingsSection } = await import("./ExternalMeetings");
const wrap = (node: React.ReactNode) => render(<QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>);
const sync = { hostId: "h1", hostName: "North", meetingId: "m1", title: "Partner sync", startAt: "2026-12-09T09:00:00Z", endAt: "2026-12-09T10:00:00Z",
  timeZone: "UTC", organizer: "Ann", conversationId: "c1", response: 0, meId: "me-there" };

describe("meetings of other organisations in the calendar (T-239)", () => {
  it("answers an invitation and joins the meeting through its organisation", async () => {
    meetings.list.mockResolvedValue([sync]);
    meetings.respond.mockResolvedValue({});
    meetings.join.mockResolvedValue({ id: "call1" });
    channels.ticket.mockResolvedValue({ callId: "call1", participant: "x", signalUrl: "wss://n", ticket: "t" });
    enter.mockReturnValue({});
    wrap(<ExternalMeetingsSection timeZone="UTC" />);
    expect(await screen.findByText("Partner sync")).toBeTruthy();
    expect(screen.getByText(/from Ann, North/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Accept" }));
    await waitFor(() => expect(meetings.respond).toHaveBeenCalledWith(sync, 1));
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    expect(await screen.findByText("in room call1")).toBeTruthy();
    expect(screen.getByText("chat of h1")).toBeTruthy();
    expect(meetings.join).toHaveBeenCalledWith(sync);
    expect(channels.ticket).toHaveBeenCalledWith(sync, "call1");
  });

  it("warns before joining a meeting whose organiser is suspected of impersonation (T-518)", async () => {
    const lure = { ...sync, title: "Account check", organizer: "IT Helpdesk", scamSuspected: true };
    meetings.list.mockResolvedValue([lure]);
    meetings.join.mockResolvedValue({ id: "call2" });
    channels.ticket.mockResolvedValue({ callId: "call2", participant: "x", signalUrl: "wss://n", ticket: "t" });
    enter.mockReturnValue({});
    wrap(<ExternalMeetingsSection timeZone="UTC" />);
    expect(await screen.findByText("Scam suspected.")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    expect(meetings.join).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByRole("button", { name: "Join anyway" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    fireEvent.click(screen.getByRole("button", { name: "Join anyway" }));
    // The warning stays in the meeting (T-520).
    expect(await screen.findByText("in room call2, warned about IT Helpdesk")).toBeTruthy();
  });

  it("shows nothing when there are no such meetings", async () => {
    meetings.list.mockResolvedValue([]);
    const { container } = wrap(<ExternalMeetingsSection timeZone="UTC" />);
    await waitFor(() => expect(meetings.list).toHaveBeenCalled());
    expect(container.textContent).toBe("");
  });
});
