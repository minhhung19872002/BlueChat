import { act, cleanup, render, screen } from "@testing-library/react";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { polls } = vi.hoisted(() => ({ polls: vi.fn() }));
vi.mock("../api/townhalls", () => ({ townHallsApi: { polls: (id: string) => polls(id) } }));
vi.mock("../modules/chat/PollCard", () => ({ PollCard: ({ poll }: { poll: { question: string } }) => <p>{poll.question}</p> }));
afterEach(() => { cleanup(); polls.mockReset(); vi.useRealTimers(); });
const { TOWN_HALL_POLLS_MS, TownHallPollsPanel, useNewPollOpens, useTownHallPolls } = await import("./TownHallPolls");

const poll = (id: string, question: string) => ({ id, question, options: [{ id: 1, text: "Yes" }], multipleSelections: false, recordNames: false,
  shareResults: true, closed: false, createdBy: "org" });

function Attendee({ attendee }: { attendee: boolean }) {
  const list = useTownHallPolls("m1", attendee);
  const [open, setOpen] = useState(false);
  useNewPollOpens(list, () => setOpen(true));
  return open ? <TownHallPollsPanel polls={list} onClose={() => setOpen(false)} /> : <p>closed</p>;
}

describe("a town hall's polls for its attendees (T-811)", () => {
  it("asks again every few seconds and opens when a new poll arrives", async () => {
    vi.useFakeTimers();
    polls.mockResolvedValueOnce([]).mockResolvedValueOnce([poll("p1", "Which topic next?")]);
    render(<Attendee attendee />);
    await act(async () => { await Promise.resolve(); });
    expect(screen.getByText("closed")).toBeTruthy();
    await act(async () => { await vi.advanceTimersByTimeAsync(TOWN_HALL_POLLS_MS); });
    expect(screen.getByRole("complementary", { name: "townHall.polls" })).toBeTruthy();
    expect(screen.getByText("Which topic next?")).toBeTruthy();
    expect(polls).toHaveBeenCalledWith("m1");
  });

  it("asks nothing for someone who is not an attendee", async () => {
    render(<Attendee attendee={false} />);
    await act(async () => { await Promise.resolve(); });
    expect(polls).not.toHaveBeenCalled();
  });
});
