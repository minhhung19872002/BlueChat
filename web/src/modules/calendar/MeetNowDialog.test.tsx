import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const create = vi.fn();
vi.mock("../../api/meetings", () => ({ meetingsApi: { create: (body: unknown) => create(body) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetNowDialog, MEET_NOW_MINUTES } = await import("./MeetNowDialog");
const made = { id: "m1", title: "Quick sync", joinCode: "123456789012", conversationId: "chat-m1" };

describe("Meet now from the calendar (T-514)", () => {
  it("gets a link once under the edited name, offers the options, then starts the same meeting", async () => {
    create.mockResolvedValue({ meeting: made, passcode: "Ab3dEf", link: "https://chat.test/meet/123456789012#k=S3cret" });
    const created = vi.fn();
    const options = vi.fn();
    const start = vi.fn();
    render(<MeetNowDialog timeZone="UTC" onClose={() => undefined} onCreated={created} onOptions={options} onStart={start} />);
    fireEvent.change(screen.getByLabelText("Meeting name"), { target: { value: "Quick sync" } });
    fireEvent.click(screen.getByRole("button", { name: "Get a link to share" }));
    // Everything someone needs to join (BUG-337): before, the passcode was made and never shown.
    expect(await screen.findByText("https://chat.test/meet/123456789012#k=S3cret")).toBeTruthy();
    expect(screen.getByText("123 456 789 012")).toBeTruthy();
    expect(screen.getByText("Ab3dEf")).toBeTruthy();
    const body = create.mock.calls[0]![0] as { title: string; startAt: string; endAt: string; invitees: unknown[]; instant?: boolean };
    expect(body.instant).toBe(true); // checked against the private Meet now policy (T-622)
    expect(body.title).toBe("Quick sync");
    expect(body.invitees).toEqual([]);
    expect(new Date(body.endAt).getTime() - new Date(body.startAt).getTime()).toBe(MEET_NOW_MINUTES * 60_000);
    expect(created).toHaveBeenCalledWith(made);

    fireEvent.click(screen.getByRole("button", { name: "Configure meeting options" }));
    expect(options).toHaveBeenCalledWith(made);
    fireEvent.click(screen.getByRole("button", { name: "Start meeting" }));
    await waitFor(() => expect(start).toHaveBeenCalledWith(made));
    expect(create).toHaveBeenCalledTimes(1);
  });

  it("starts at once without a link first, and says why when it could not be made", async () => {
    create.mockRejectedValueOnce(new Error("You can't schedule meetings.")).mockResolvedValueOnce({ meeting: made, passcode: "x" });
    const start = vi.fn();
    render(<MeetNowDialog timeZone="UTC" onClose={() => undefined} onCreated={() => undefined} onOptions={() => undefined} onStart={start} />);
    fireEvent.click(screen.getByRole("button", { name: "Start meeting" }));
    expect(await screen.findByRole("alert")).toHaveProperty("textContent", "You can't schedule meetings.");
    fireEvent.click(screen.getByRole("button", { name: "Start meeting" }));
    await waitFor(() => expect(start).toHaveBeenCalledWith(made));
  });
});
