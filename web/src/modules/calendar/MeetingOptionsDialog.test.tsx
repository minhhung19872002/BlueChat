import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";
import { MeetingOptionsDialog } from "./MeetingOptionsDialog";

const { options } = vi.hoisted(() => ({ options: vi.fn() }));
vi.mock("../../api/meetings", () => ({
  meetingsApi: { options: () => options(), setOptions: vi.fn().mockResolvedValue(undefined) },
}));
vi.mock("../chat/PollDrafts", () => ({ PollDrafts: () => null }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
afterEach(cleanup);

const base = { lobbyBypass: "Organization", presenters: "Specific", presenterIds: [], attendeeMic: true, attendeeCamera: true, chat: "On",
  reactions: true, recordAutomatically: false, locked: false, hideAttendeeNames: false, allowForwarding: true, qaModerated: false, coOrganizerIds: [] };
const meeting = { id: "m1", title: "Review", organizerId: "me", invitees: [] } as unknown as Meeting;
const open = () => render(<QueryClientProvider client={new QueryClient()}><MeetingOptionsDialog meeting={meeting} me="me" onClose={() => undefined} /></QueryClientProvider>);

describe("meeting options: hidden attendee names (T-507)", () => {
  it("keep chosen presenters while names are hidden, and say what stays visible", async () => {
    options.mockResolvedValue(base);
    open();
    const hide = await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement;
    expect(hide.disabled).toBe(false);
    fireEvent.click(hide);
    expect(screen.getByText("meetingOptions.hideAttendeeNamesNote")).toBeTruthy();
    expect((screen.getByRole("option", { name: "meetingOptions.presenters_Everyone" }) as HTMLOptionElement).disabled).toBe(true);
  });

  it("cannot be turned off once saved on, nor on with everyone presenting", async () => {
    options.mockResolvedValue({ ...base, hideAttendeeNames: true });
    open();
    expect((await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement).disabled).toBe(true);
    cleanup();
    options.mockResolvedValue({ ...base, presenters: "Everyone" });
    open();
    expect((await screen.findByLabelText("meetingOptions.hideAttendeeNames") as HTMLInputElement).disabled).toBe(true);
  });
});
