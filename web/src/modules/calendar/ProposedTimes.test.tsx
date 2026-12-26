import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { MeetingResponse, type Meeting } from "../../api/meetings";

const respond = vi.fn((..._args: unknown[]) => Promise.resolve({}));
const acceptProposal = vi.fn((..._args: unknown[]) => Promise.resolve({}));
vi.mock("../../api/meetings", async (original) => ({
  ...(await original<typeof import("../../api/meetings")>()),
  meetingsApi: { respond: (...args: unknown[]) => respond(...args), acceptProposal: (...args: unknown[]) => acceptProposal(...args) },
}));
const { ProposedTimes, ProposeTime } = await import("./ProposedTimes");

const zone = "Asia/Ho_Chi_Minh";
const meeting = (invitee: object = {}) => ({ id: "m1", title: "Review", organizerId: "org", startAt: "2030-05-06T02:00:00Z", endAt: "2030-05-06T02:30:00Z",
  invitees: [{ userId: "an", email: null, displayName: "An", required: true, response: 0, ...invitee }] }) as unknown as Meeting;
afterEach(() => { cleanup(); vi.clearAllMocks(); });

describe("another time for a meeting (T-1007)", () => {
  it("goes with a tentative answer, or a decline, once it is another time", async () => {
    const done = vi.fn();
    render(<ProposeTime meeting={meeting()} timeZone={zone} onDone={done} />);
    fireEvent.click(screen.getByRole("button", { name: "Propose another time" }));
    const send = screen.getByRole("button", { name: "Send proposal" }) as HTMLButtonElement;
    expect(send.disabled).toBe(true); // the meeting's own time
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "14:00" } });
    fireEvent.change(screen.getByLabelText("Answer"), { target: { value: "declined" } });
    fireEvent.change(screen.getByLabelText("Note to the organiser"), { target: { value: " In class " } });
    fireEvent.click(send);
    await waitFor(() => expect(done).toHaveBeenCalled());
    expect(respond).toHaveBeenCalledWith("m1", MeetingResponse.Declined, "In class", undefined, { startAt: "2030-05-06T07:00:00.000Z", endAt: "2030-05-06T07:30:00.000Z" });
  });

  it("is taken by the organiser, as they saw it; whoever proposed only sees theirs", async () => {
    const proposal = { proposedStartAt: "2030-05-06T07:00:00Z", proposedEndAt: "2030-05-06T07:30:00Z" };
    const { rerender } = render(<ProposedTimes meeting={meeting(proposal)} me="an" timeZone={zone} onDone={vi.fn()} />);
    expect(screen.getByText(/^You proposed .*(02:00|2:00|14:00)/)).toBeTruthy();
    expect(screen.queryByRole("button")).toBeNull();
    acceptProposal.mockRejectedValueOnce(new Error("409"));
    rerender(<ProposedTimes meeting={meeting(proposal)} me="org" timeZone={zone} onDone={vi.fn()} />);
    fireEvent.click(screen.getByRole("button", { name: "Move to this time" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(acceptProposal).toHaveBeenCalledWith("m1", { userId: "an" }, "2030-05-06T07:00:00Z");
  });

  it("of someone invited by e-mail is under their address (T-1010)", async () => {
    render(<ProposedTimes meeting={meeting({ userId: null, email: "guest@partner.test", displayName: null, proposedStartAt: "2030-05-06T07:00:00Z", proposedEndAt: "2030-05-06T07:30:00Z" })}
      me="org" timeZone={zone} onDone={vi.fn()} />);
    expect(screen.getByText(/^guest@partner\.test proposed /)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Move to this time" }));
    await waitFor(() => expect(acceptProposal).toHaveBeenCalledWith("m1", { email: "guest@partner.test" }, "2030-05-06T07:00:00Z"));
  });
});
