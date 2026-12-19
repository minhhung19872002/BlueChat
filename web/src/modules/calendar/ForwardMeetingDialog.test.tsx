import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Meeting } from "../../api/meetings";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { meetingsApi } = vi.hoisted(() => ({ meetingsApi: { forward: vi.fn().mockResolvedValue({}) } }));
vi.mock("../../api/meetings", () => ({ meetingsApi }));
vi.mock("../../api/client", () => ({ api: { people: vi.fn() } }));
vi.mock("../chat/ChatPeople", () => ({
  PeoplePicker: ({ onChange }: { onChange: (people: { userId: string; displayName: string }[]) => void }) =>
    <button type="button" onClick={() => onChange([{ userId: "u2", displayName: "Binh" }])}>pick</button>,
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ForwardMeetingDialog } = await import("./ForwardMeetingDialog");
const occurrence = { id: "m1", title: "Standup", recurrence: "FREQ=DAILY", occurrenceStart: "2026-12-22T03:00:00Z", organizerId: "o", invitees: [] } as unknown as Meeting;

describe("forwarding one occurrence (T-747)", () => {
  it("forwards just this event by default, or the whole series", async () => {
    render(<ForwardMeetingDialog meeting={occurrence} onClose={vi.fn()} onForwarded={vi.fn()} />);
    expect((screen.getByRole("radio", { name: "meeting.forwardOccurrence" }) as HTMLInputElement).checked).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "pick" }));
    fireEvent.click(screen.getByRole("button", { name: "meeting.forwardSend" }));
    await waitFor(() => expect(meetingsApi.forward).toHaveBeenCalledWith("m1", ["u2"], null, "2026-12-22T03:00:00Z"));
    cleanup();
    render(<ForwardMeetingDialog meeting={occurrence} onClose={vi.fn()} onForwarded={vi.fn()} />);
    fireEvent.click(screen.getByRole("radio", { name: "meeting.forwardWholeSeries" }));
    fireEvent.click(screen.getByRole("button", { name: "pick" }));
    fireEvent.click(screen.getByRole("button", { name: "meeting.forwardSend" }));
    await waitFor(() => expect(meetingsApi.forward).toHaveBeenLastCalledWith("m1", ["u2"], null, null));
  });
});
